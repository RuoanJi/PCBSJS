using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FuturLab;
using HarmonyLib;
using UnityEngine;

namespace PCBSJS;

public enum ShoppingItemStatus
{
    InCart,
    Ordered,
    Delivered
}

public class JobShoppingItem
{
    public string PartId;
    public int Quantity;
    public int UnitCost;
    public ShoppingItemStatus Status;
    public int ExpectedDeliveryDay;
}

public sealed class WillItRunSpecSnapshot
{
    public string GameName;
    public string SpecLabel;
    public string Ram;
    public string Vram;
    public string Storage;
    public string Cpu;
    public string Gpu;

    public static WillItRunSpecSnapshot FromDesc(ProgramRequirementsDesc desc)
    {
        if (desc == null)
        {
            return null;
        }

        string specLabel = null;
        try
        {
            specLabel = ("WillItRun/" + desc.m_type).Localized(true);
        }
        catch { }

        if (string.IsNullOrEmpty(specLabel) || specLabel.StartsWith("WillItRun/", StringComparison.Ordinal))
        {
            specLabel = desc.m_type switch
            {
                ProgramRequirementsDesc.Type.min => "Minimum Spec",
                ProgramRequirementsDesc.Type.rec => "Recommended Spec",
                ProgramRequirementsDesc.Type.x4k => "4K Spec",
                _ => desc.m_type.ToString()
            };
        }

        return new WillItRunSpecSnapshot
        {
            GameName = !string.IsNullOrEmpty(desc.m_uiName) ? desc.m_uiName : (desc.m_name ?? "Unknown Game"),
            SpecLabel = specLabel,
            Ram = desc.GetNeedsText(ProgramRequirementsDesc.Category.RAM) ?? string.Empty,
            Vram = desc.GetNeedsText(ProgramRequirementsDesc.Category.VRAM) ?? string.Empty,
            Storage = desc.GetNeedsText(ProgramRequirementsDesc.Category.Storage) ?? string.Empty,
            Cpu = desc.GetNeedsText(ProgramRequirementsDesc.Category.CPU) ?? string.Empty,
            Gpu = desc.GetNeedsText(ProgramRequirementsDesc.Category.GPU) ?? string.Empty
        };
    }

    public WillItRunSpecSnapshot Clone()
    {
        return new WillItRunSpecSnapshot
        {
            GameName = GameName,
            SpecLabel = SpecLabel,
            Ram = Ram,
            Vram = Vram,
            Storage = Storage,
            Cpu = Cpu,
            Gpu = Gpu
        };
    }

    public string ToClipboardText()
    {
        return $"{GameName} ({SpecLabel})\nRAM: {Ram} | VRAM: {Vram} | Storage: {Storage}\nCPU: {Cpu}\nGPU: {Gpu}";
    }
}

public static class ShoppingListStore
{
    public const int RigBuildReservationId = -1;

    private static readonly Dictionary<int, List<JobShoppingItem>> JobLists = new();
    private static readonly Dictionary<int, WillItRunSpecSnapshot> JobWillItRunSpecs = new();
    private static readonly List<int> CartOrderHistory = new(); // Tracks most-recent jobId per cart add for RemoveItem attribution
    private static readonly Dictionary<int, ComputerSave> BuildBoundComputers = new();
    private static readonly Dictionary<ComputerSave, int> ComputerBoundBuilds = new();

    public static int? ActiveTargetJobId { get; set; }
    public static int? ActiveBuildFocusId { get; set; }
    public static WillItRunSpecSnapshot CopiedWillItRunSpec { get; private set; }

    public static bool IsRigBuildId(int id) => id < 0;

    public static event Action OnChanged;

    private static void NotifyChanged()
    {
        OnChanged?.Invoke();
    }

    public static void SetCopiedWillItRunSpec(WillItRunSpecSnapshot spec)
    {
        CopiedWillItRunSpec = spec?.Clone();
        if (CopiedWillItRunSpec != null)
        {
            try
            {
                GUIUtility.systemCopyBuffer = CopiedWillItRunSpec.ToClipboardText();
            }
            catch { }
        }
        NotifyChanged();
    }

    public static WillItRunSpecSnapshot GetWillItRunSpecForJob(int jobId)
    {
        return JobWillItRunSpecs.TryGetValue(jobId, out WillItRunSpecSnapshot spec) ? spec : null;
    }

    public static bool PasteWillItRunSpecToJob(int jobId)
    {
        if (CopiedWillItRunSpec == null)
        {
            return false;
        }

        JobWillItRunSpecs[jobId] = CopiedWillItRunSpec.Clone();
        NotifyChanged();
        return true;
    }

    public static void ClearWillItRunSpecForJob(int jobId)
    {
        if (JobWillItRunSpecs.Remove(jobId))
        {
            NotifyChanged();
        }
    }

    public static bool IsActiveJob(Job job)
    {
        if (job == null || job.GetJobType() == JobDesc.Type.MESSAGE)
        {
            return false;
        }

        Job.Status status = job.GetStatus();
        return status == Job.Status.NEW ||
               status == Job.Status.READ ||
               status == Job.Status.IN_TRANSIT ||
               status == Job.Status.ACCEPTED ||
               status == Job.Status.FINISHED;
    }

    public static List<Job> GetActiveJobs()
    {
        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            return new List<Job>();
        }

        return career.GetJobs()
            .Where(IsActiveJob)
            .OrderByDescending(j => j.GetId())
            .ToList();
    }

    public static Job FindJobById(int jobId)
    {
        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            return null;
        }

        return career.GetJobs().FirstOrDefault(j => j.GetId() == jobId);
    }

    public static string GetJobShortLabel(Job job)
    {
        if (job == null)
        {
            return "Unknown Job";
        }

        string from = job.GetFrom() ?? $"Job #{job.GetId()}";
        int atIdx = from.IndexOf('@');
        string shortFrom = atIdx > 0 ? from.Substring(0, atIdx) : from;
        if (shortFrom.Length > 18)
        {
            shortFrom = shortFrom.Substring(0, 17) + "…";
        }
        return $"#{job.GetId()} {shortFrom}";
    }

    public static List<JobShoppingItem> GetItemsForJob(int jobId)
    {
        RefreshDeliveryStatuses();
        if (JobLists.TryGetValue(jobId, out List<JobShoppingItem> list))
        {
            return list;
        }
        return new List<JobShoppingItem>();
    }

    public static int GetPlannedCostForJob(int jobId)
    {
        return GetItemsForJob(jobId).Sum(x => x.UnitCost * x.Quantity);
    }

    public static void AddToCart(int jobId, string partId, int unitCost)
    {
        if (string.IsNullOrEmpty(partId))
        {
            return;
        }

        if (!JobLists.TryGetValue(jobId, out List<JobShoppingItem> list))
        {
            list = new List<JobShoppingItem>();
            JobLists[jobId] = list;
        }

        JobShoppingItem existing = list.FirstOrDefault(x => x.PartId == partId && x.Status == ShoppingItemStatus.InCart);
        if (existing != null)
        {
            existing.Quantity++;
            existing.UnitCost = unitCost;
        }
        else
        {
            list.Add(new JobShoppingItem
            {
                PartId = partId,
                Quantity = 1,
                UnitCost = unitCost,
                Status = ShoppingItemStatus.InCart,
                ExpectedDeliveryDay = -1
            });
        }

        CartOrderHistory.Add(jobId);
        NotifyChanged();
    }

    public static void RemoveOneFromCartForJob(int jobId, string partId)
    {
        if (string.IsNullOrEmpty(partId))
        {
            return;
        }

        if (jobId != 0 && TryDecrementInCart(jobId, partId))
        {
            int histIdx = CartOrderHistory.LastIndexOf(jobId);
            if (histIdx >= 0)
            {
                CartOrderHistory.RemoveAt(histIdx);
            }
            NotifyChanged();
            return;
        }

        RemoveOneFromCart(partId);
    }

    public static void RemoveOneFromCart(string partId)
    {
        if (string.IsNullOrEmpty(partId))
        {
            return;
        }

        // Prefer removing from the most recently added job that has this part InCart
        for (int i = CartOrderHistory.Count - 1; i >= 0; i--)
        {
            int jobId = CartOrderHistory[i];
            if (TryDecrementInCart(jobId, partId))
            {
                CartOrderHistory.RemoveAt(i);
                NotifyChanged();
                return;
            }
        }

        // Fallback: any job with this part InCart
        foreach (int jobId in JobLists.Keys.ToList())
        {
            if (TryDecrementInCart(jobId, partId))
            {
                NotifyChanged();
                return;
            }
        }
    }

    private static bool TryDecrementInCart(int jobId, string partId)
    {
        if (!JobLists.TryGetValue(jobId, out List<JobShoppingItem> list))
        {
            return false;
        }

        JobShoppingItem item = list.FirstOrDefault(x => x.PartId == partId && x.Status == ShoppingItemStatus.InCart);
        if (item == null)
        {
            return false;
        }

        item.Quantity--;
        if (item.Quantity <= 0)
        {
            list.Remove(item);
        }
        if (list.Count == 0)
        {
            JobLists.Remove(jobId);
        }
        return true;
    }

    public static void RemoveItemFromJob(int jobId, JobShoppingItem item)
    {
        if (!JobLists.TryGetValue(jobId, out List<JobShoppingItem> list))
        {
            return;
        }

        if (list.Remove(item))
        {
            if (list.Count == 0)
            {
                JobLists.Remove(jobId);
            }
            NotifyChanged();
        }
    }

    public static void OnCartPurchased(int deliveryWorkingDays, bool sameDayOrImmediate)
    {
        CareerStatus career = CareerStatus.Get();
        int today = career?.GetToday() ?? 0;
        int arrivalDay = sameDayOrImmediate || deliveryWorkingDays <= 0
            ? today
            : (career?.GetCalendar()?.GetWorkingDaysAfter(today, deliveryWorkingDays) ?? (today + deliveryWorkingDays));

        bool changed = false;
        foreach (KeyValuePair<int, List<JobShoppingItem>> kv in JobLists)
        {
            List<JobShoppingItem> list = kv.Value;
            List<JobShoppingItem> inCartItems = list.Where(x => x.Status == ShoppingItemStatus.InCart).ToList();
            foreach (JobShoppingItem item in inCartItems)
            {
                ShoppingItemStatus newStatus = sameDayOrImmediate || deliveryWorkingDays <= 0
                    ? ShoppingItemStatus.Delivered
                    : ShoppingItemStatus.Ordered;

                JobShoppingItem mergeTarget = list.FirstOrDefault(x =>
                    x != item &&
                    x.PartId == item.PartId &&
                    x.Status == newStatus &&
                    (newStatus == ShoppingItemStatus.Delivered || x.ExpectedDeliveryDay == arrivalDay));

                if (mergeTarget != null)
                {
                    mergeTarget.Quantity += item.Quantity;
                    list.Remove(item);
                }
                else
                {
                    item.Status = newStatus;
                    item.ExpectedDeliveryDay = arrivalDay;
                }
                changed = true;
            }
        }

        CartOrderHistory.Clear();
        if (changed)
        {
            NotifyChanged();
        }
    }

    public static List<KeyValuePair<int, int>> GetJobsForCartPart(string partId)
    {
        List<KeyValuePair<int, int>> result = new();
        if (string.IsNullOrEmpty(partId))
        {
            return result;
        }

        foreach (KeyValuePair<int, List<JobShoppingItem>> kv in JobLists)
        {
            int qty = kv.Value
                .Where(x => x.PartId == partId && x.Status == ShoppingItemStatus.InCart)
                .Sum(x => x.Quantity);
            if (qty > 0)
            {
                result.Add(new KeyValuePair<int, int>(kv.Key, qty));
            }
        }

        return result;
    }

    public static void RefreshDeliveryStatuses()
    {
        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            return;
        }

        int today = career.GetToday();
        foreach (KeyValuePair<int, List<JobShoppingItem>> kv in JobLists)
        {
            List<JobShoppingItem> list = kv.Value;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                JobShoppingItem item = list[i];
                if (item.Status == ShoppingItemStatus.Ordered && item.ExpectedDeliveryDay >= 0 && today >= item.ExpectedDeliveryDay)
                {
                    JobShoppingItem existingDelivered = list.FirstOrDefault(x =>
                        x != item && x.PartId == item.PartId && x.Status == ShoppingItemStatus.Delivered);
                    if (existingDelivered != null)
                    {
                        existingDelivered.Quantity += item.Quantity;
                        list.RemoveAt(i);
                    }
                    else
                    {
                        item.Status = ShoppingItemStatus.Delivered;
                    }
                }
            }
        }
    }

    public static string GetDisplayStatus(Job job, JobShoppingItem item)
    {
        if (item.Status == ShoppingItemStatus.InCart)
        {
            return "In Cart";
        }

        if (job != null)
        {
            ComputerSave comp = job.GetComputer();
            if (comp != null)
            {
                int installedCount = comp.GetAllParts().Count(p => p != null && p.GetPartId() == item.PartId);
                if (installedCount >= item.Quantity)
                {
                    return "Installed";
                }
            }
        }

        if (item.Status == ShoppingItemStatus.Ordered)
        {
            CareerStatus career = CareerStatus.Get();
            int today = career?.GetToday() ?? 0;
            if (item.ExpectedDeliveryDay > today)
            {
                int daysLeft = item.ExpectedDeliveryDay - today;
                return daysLeft == 1 ? "Ordered (1d)" : $"Ordered ({daysLeft}d)";
            }
            return "Ordered";
        }

        CareerStatus status = CareerStatus.Get();
        if (status != null)
        {
            int owned = status.GetInventory().Count(p => p != null && p.GetPartId() == item.PartId && !p.IsBroken());
            if (owned >= item.Quantity)
            {
                return "Ready";
            }
        }

        return "Delivered";
    }

    public static void PruneInactiveJobs()
    {
        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            return;
        }

        HashSet<int> keepIds = new(
            career.GetJobs()
                .Where(j => j.GetStatus() != Job.Status.DONE && j.GetStatus() != Job.Status.EXPIRED)
                .Select(j => j.GetId()));

        List<int> toRemove = JobLists.Keys.Where(id => !keepIds.Contains(id)).ToList();
        foreach (int id in toRemove)
        {
            JobLists.Remove(id);
        }

        List<int> specsToRemove = JobWillItRunSpecs.Keys.Where(id => !keepIds.Contains(id)).ToList();
        foreach (int id in specsToRemove)
        {
            JobWillItRunSpecs.Remove(id);
        }

        if (ActiveTargetJobId.HasValue && !keepIds.Contains(ActiveTargetJobId.Value))
        {
            ActiveTargetJobId = null;
        }
    }

    public static void Clear()
    {
        JobLists.Clear();
        JobWillItRunSpecs.Clear();
        CartOrderHistory.Clear();
        BuildBoundComputers.Clear();
        ComputerBoundBuilds.Clear();
        ActiveTargetJobId = null;
        NotifyChanged();
    }

    public static bool IsOwnedPartReservedForBuild(int targetId, string partId)
    {
        if (string.IsNullOrEmpty(partId) || !JobLists.TryGetValue(targetId, out List<JobShoppingItem> list))
        {
            return false;
        }

        return list.Any(i => i.PartId == partId && i.Status == ShoppingItemStatus.Delivered && i.Quantity > 0);
    }

    public static void ReserveOwnedPartForBuild(int targetId, string partId, int quantity = 1)
    {
        if (string.IsNullOrEmpty(partId) || quantity <= 0)
        {
            return;
        }

        if (!JobLists.TryGetValue(targetId, out List<JobShoppingItem> list))
        {
            list = new List<JobShoppingItem>();
            JobLists[targetId] = list;
        }

        JobShoppingItem existing = list.FirstOrDefault(i =>
            i.PartId == partId && i.Status == ShoppingItemStatus.Delivered && i.UnitCost == 0);
        if (existing != null)
        {
            existing.Quantity = Math.Max(existing.Quantity, quantity);
        }
        else
        {
            list.Add(new JobShoppingItem
            {
                PartId = partId,
                Quantity = quantity,
                UnitCost = 0,
                Status = ShoppingItemStatus.Delivered,
                ExpectedDeliveryDay = 0
            });
        }

        NotifyChanged();
    }

    public static void UnreserveOwnedPartForBuild(int targetId, string partId)
    {
        if (string.IsNullOrEmpty(partId) || !JobLists.TryGetValue(targetId, out List<JobShoppingItem> list))
        {
            return;
        }

        int removed = list.RemoveAll(i =>
            i.PartId == partId && i.Status == ShoppingItemStatus.Delivered && i.UnitCost == 0);
        if (removed > 0)
        {
            if (list.Count == 0)
            {
                JobLists.Remove(targetId);
            }
            NotifyChanged();
        }
    }

    public static int GetPlannedQuantityForPart(int targetId, string partId)
    {
        if (string.IsNullOrEmpty(partId) || !JobLists.TryGetValue(targetId, out List<JobShoppingItem> list))
        {
            return 0;
        }

        int total = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].PartId == partId)
            {
                total += list[i].Quantity;
            }
        }
        return total;
    }

    public static int GetPlannedNewQuantityForPart(int targetId, string partId)
    {
        if (string.IsNullOrEmpty(partId) || !JobLists.TryGetValue(targetId, out List<JobShoppingItem> list))
        {
            return 0;
        }

        int total = 0;
        for (int i = 0; i < list.Count; i++)
        {
            JobShoppingItem item = list[i];
            if (item != null && item.PartId == partId && (item.Status == ShoppingItemStatus.InCart || item.UnitCost > 0))
            {
                total += item.Quantity;
            }
        }
        return total;
    }

    public static int GetReservedOwnedQuantityForPart(int targetId, string partId)
    {
        if (string.IsNullOrEmpty(partId) || !JobLists.TryGetValue(targetId, out List<JobShoppingItem> list))
        {
            return 0;
        }

        int total = 0;
        for (int i = 0; i < list.Count; i++)
        {
            JobShoppingItem item = list[i];
            if (item != null && item.PartId == partId && item.Status == ShoppingItemStatus.Delivered && item.UnitCost == 0)
            {
                total += item.Quantity;
            }
        }
        return total;
    }

    public static Dictionary<string, int> GetOtherBuildsReservedOwnedCounts(int excludeBuildId)
    {
        PruneStaleBuildBindings();
        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<int, List<JobShoppingItem>> kv in JobLists)
        {
            if (kv.Key == excludeBuildId || kv.Value == null)
            {
                continue;
            }
            if (kv.Key > 0 && !IsActiveJob(FindJobById(kv.Key)))
            {
                continue;
            }

            ComputerSave boundComp = GetBoundComputerForBuild(kv.Key);
            foreach (JobShoppingItem item in kv.Value)
            {
                if (item != null && !string.IsNullOrEmpty(item.PartId) &&
                    item.Status == ShoppingItemStatus.Delivered && item.UnitCost == 0 && item.Quantity > 0)
                {
                    int installed = boundComp != null
                        ? boundComp.GetAllParts().Count(p => p != null && p.GetPartId() == item.PartId)
                        : 0;
                    int left = item.Quantity - installed;
                    if (left > 0)
                    {
                        counts.TryGetValue(item.PartId, out int cur);
                        counts[item.PartId] = cur + left;
                    }
                }
            }
        }
        return counts;
    }

    public static bool HasCommittedItemsForBuild(int targetId)
    {
        if (!JobLists.TryGetValue(targetId, out List<JobShoppingItem> list) || list.Count == 0)
        {
            return false;
        }
        return list.Any(e => e != null && e.Quantity > 0);
    }

    public static List<int> GetCommittedRigBuildIds()
    {
        return JobLists
            .Where(kv => IsRigBuildId(kv.Key) && kv.Value != null && kv.Value.Any(e => e != null && e.Quantity > 0))
            .Select(kv => kv.Key)
            .OrderByDescending(id => id) // -1, -2, -3, ...
            .ToList();
    }

    public sealed class ActiveBuildOption
    {
        public int BuildId;
        public string Label;
        public int RemainingCount;
        public int TotalCount;
        public bool IsBoundToCurrentPc;
        public bool IsBoundToOtherPc;
    }

    public static ComputerSave GetBoundComputerForBuild(int buildId)
    {
        return BuildBoundComputers.TryGetValue(buildId, out ComputerSave comp) ? comp : null;
    }

    public static void BindComputerToBuild(ComputerSave comp, int buildId)
    {
        if (comp == null || buildId == 0)
        {
            return;
        }

        if (ComputerBoundBuilds.TryGetValue(comp, out int oldBuildId) && oldBuildId != buildId)
        {
            BuildBoundComputers.Remove(oldBuildId);
        }

        if (BuildBoundComputers.TryGetValue(buildId, out ComputerSave oldComp) && oldComp != comp)
        {
            ComputerBoundBuilds.Remove(oldComp);
        }

        BuildBoundComputers[buildId] = comp;
        ComputerBoundBuilds[comp] = buildId;
    }

    private static void UnbindBuild(int buildId)
    {
        if (BuildBoundComputers.TryGetValue(buildId, out ComputerSave comp))
        {
            BuildBoundComputers.Remove(buildId);
            if (comp != null && ComputerBoundBuilds.TryGetValue(comp, out int cur) && cur == buildId)
            {
                ComputerBoundBuilds.Remove(comp);
            }
        }
    }

    private static HashSet<ComputerSave> CollectLiveWorkshopComputers()
    {
        HashSet<ComputerSave> live = new();
        WorkshopController workshop = WorkshopController.Get();
        SaveLoadSystem slsys = workshop != null ? workshop.slsys : null;
        if (slsys == null)
        {
            return live;
        }

        if (slsys.localSaveGame?.computersInStorage != null)
        {
            foreach (ComputerSave c in slsys.localSaveGame.computersInStorage)
            {
                if (c != null) live.Add(c);
            }
        }

        if (slsys.benchSlots != null)
        {
            foreach (BenchSlot slot in slsys.benchSlots)
            {
                ComputerSave c = slot != null ? slot.GetComputer() : null;
                if (c != null) live.Add(c);
            }
        }

        return live;
    }

    public static void PruneStaleBuildBindings()
    {
        if (BuildBoundComputers.Count == 0)
        {
            return;
        }

        CareerStatus career = CareerStatus.Get();
        HashSet<ComputerSave> livePcs = CollectLiveWorkshopComputers();
        bool hasWorkshopInfo = livePcs.Count > 0 || WorkshopController.Get()?.slsys != null;

        List<int> toUnbind = new();
        List<int> toClearFreeBuild = new();

        foreach (KeyValuePair<int, ComputerSave> kv in BuildBoundComputers)
        {
            int buildId = kv.Key;
            ComputerSave comp = kv.Value;
            if (comp == null || !HasActiveBuildReservation(buildId))
            {
                toUnbind.Add(buildId);
                continue;
            }

            bool listedOnPCBay = career != null && career.GetAuction(comp) != null;
            bool missingFromWorkshop = hasWorkshopInfo && !livePcs.Contains(comp);

            if (listedOnPCBay || missingFromWorkshop)
            {
                toUnbind.Add(buildId);
                if (IsRigBuildId(buildId))
                {
                    toClearFreeBuild.Add(buildId);
                }
            }
        }

        foreach (int id in toUnbind)
        {
            UnbindBuild(id);
        }

        bool clearedAny = false;
        foreach (int id in toClearFreeBuild)
        {
            if (JobLists.Remove(id))
            {
                clearedAny = true;
            }
        }

        if (clearedAny)
        {
            NotifyChanged();
        }
    }

    private static bool BuildPlansCasePart(int buildId, string casePartId)
    {
        if (string.IsNullOrEmpty(casePartId) || !JobLists.TryGetValue(buildId, out List<JobShoppingItem> list))
        {
            return false;
        }

        for (int i = 0; i < list.Count; i++)
        {
            JobShoppingItem item = list[i];
            if (item != null && item.Status != ShoppingItemStatus.InCart && item.Quantity > 0 &&
                string.Equals(item.PartId, casePartId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static int CountNonCasePartMatches(int buildId, ComputerSave comp)
    {
        if (comp == null || !JobLists.TryGetValue(buildId, out List<JobShoppingItem> list))
        {
            return 0;
        }

        string casePartId = comp.caseID != null ? comp.caseID.GetPartId() : null;
        HashSet<string> installedIds = new(StringComparer.OrdinalIgnoreCase);
        foreach (PartInstance pi in comp.GetAllParts())
        {
            if (pi == null) continue;
            string pid = pi.GetPartId();
            if (!string.IsNullOrEmpty(pid) && !string.Equals(pid, casePartId, StringComparison.OrdinalIgnoreCase))
            {
                installedIds.Add(pid);
            }
        }

        if (installedIds.Count == 0)
        {
            return 0;
        }

        int matches = 0;
        foreach (JobShoppingItem item in list)
        {
            if (item != null && item.Status != ShoppingItemStatus.InCart && item.Quantity > 0 &&
                !string.IsNullOrEmpty(item.PartId) && installedIds.Contains(item.PartId))
            {
                matches++;
            }
        }
        return matches;
    }

    private static int CountRemainingPartsForBuild(int buildId, ComputerSave comp)
    {
        if (!JobLists.TryGetValue(buildId, out List<JobShoppingItem> list))
        {
            return 0;
        }

        Dictionary<string, int> byPart = new(StringComparer.OrdinalIgnoreCase);
        foreach (JobShoppingItem entry in list)
        {
            if (entry == null || entry.Status == ShoppingItemStatus.InCart || string.IsNullOrEmpty(entry.PartId) || entry.Quantity <= 0)
            {
                continue;
            }
            byPart.TryGetValue(entry.PartId, out int cur);
            byPart[entry.PartId] = cur + entry.Quantity;
        }

        int remaining = 0;
        foreach (KeyValuePair<string, int> pkv in byPart)
        {
            int installed = comp != null
                ? comp.GetAllParts().Count(p => p != null && p.GetPartId() == pkv.Key)
                : 0;
            remaining += Mathf.Max(0, pkv.Value - installed);
        }
        return remaining;
    }

    public static int ResolveEffectiveFreeBuildFocusId(ComputerSave currentComputer = null)
    {
        PruneStaleBuildBindings();

        if (currentComputer != null)
        {
            // 1. Already bound to this exact physical PC
            if (ComputerBoundBuilds.TryGetValue(currentComputer, out int boundId) && HasActiveBuildReservation(boundId))
            {
                return boundId;
            }

            // Collect all unbound active builds (Free Builds + active BUILD jobs not bound to another PC)
            List<int> unboundBuilds = new();
            foreach (int key in JobLists.Keys)
            {
                if (!HasActiveBuildReservation(key))
                {
                    continue;
                }
                if (!IsRigBuildId(key))
                {
                    Job j = FindJobById(key);
                    if (j == null || j.GetJobType() != JobDesc.Type.BUILD)
                    {
                        continue;
                    }
                    if (j.GetComputer() != null && j.GetComputer() != currentComputer)
                    {
                        continue;
                    }
                }
                if (BuildBoundComputers.TryGetValue(key, out ComputerSave otherComp) && otherComp != null && otherComp != currentComputer)
                {
                    continue;
                }
                unboundBuilds.Add(key);
            }

            // Order Free Builds -1, -2, -3... and jobs ascending
            unboundBuilds.Sort((a, b) =>
            {
                bool aFree = IsRigBuildId(a);
                bool bFree = IsRigBuildId(b);
                if (aFree != bFree) return aFree ? -1 : 1;
                return aFree ? b.CompareTo(a) : a.CompareTo(b);
            });

            if (unboundBuilds.Count == 0)
            {
                return 0;
            }

            // 2. If this PC already has non-case parts installed, auto-match & bind to the best-matching unbound build
            if (!currentComputer.IsEmptyCase())
            {
                int bestId = 0;
                int bestMatches = 0;
                foreach (int candId in unboundBuilds)
                {
                    int m = CountNonCasePartMatches(candId, currentComputer);
                    if (m > bestMatches)
                    {
                        bestMatches = m;
                        bestId = candId;
                    }
                }
                if (bestId != 0)
                {
                    BindComputerToBuild(currentComputer, bestId);
                    return bestId;
                }
            }

            string casePartId = currentComputer.caseID != null ? currentComputer.caseID.GetPartId() : null;

            // 3. Prefer ActiveBuildFocusId if it is unbound and matches this case model
            if (ActiveBuildFocusId.HasValue && unboundBuilds.Contains(ActiveBuildFocusId.Value) &&
                BuildPlansCasePart(ActiveBuildFocusId.Value, casePartId))
            {
                if (!currentComputer.IsEmptyCase()) BindComputerToBuild(currentComputer, ActiveBuildFocusId.Value);
                return ActiveBuildFocusId.Value;
            }

            // 4. First unbound build that plans this case model
            foreach (int candId in unboundBuilds)
            {
                if (BuildPlansCasePart(candId, casePartId))
                {
                    if (!currentComputer.IsEmptyCase()) BindComputerToBuild(currentComputer, candId);
                    return candId;
                }
            }

            // 5. Fallback: ActiveBuildFocusId if unbound, else first unbound build
            int chosen = (ActiveBuildFocusId.HasValue && unboundBuilds.Contains(ActiveBuildFocusId.Value))
                ? ActiveBuildFocusId.Value
                : unboundBuilds[0];
            if (!currentComputer.IsEmptyCase())
            {
                BindComputerToBuild(currentComputer, chosen);
            }
            return chosen;
        }

        // No specific computer on bench (general inventory view)
        if (ActiveBuildFocusId.HasValue && HasActiveBuildReservation(ActiveBuildFocusId.Value))
        {
            return ActiveBuildFocusId.Value;
        }

        if (ActiveTargetJobId.HasValue && HasActiveBuildReservation(ActiveTargetJobId.Value))
        {
            Job j = FindJobById(ActiveTargetJobId.Value);
            if (j != null && j.GetJobType() == JobDesc.Type.BUILD)
            {
                return ActiveTargetJobId.Value;
            }
        }

        if (HasActiveBuildReservation(RigBuildReservationId))
        {
            return RigBuildReservationId;
        }

        foreach (int key in JobLists.Keys)
        {
            if (HasActiveBuildReservation(key))
            {
                if (IsRigBuildId(key)) return key;
                Job j = FindJobById(key);
                if (j != null && j.GetJobType() == JobDesc.Type.BUILD)
                {
                    return key;
                }
            }
        }

        return RigBuildReservationId;
    }

    private static bool HasActiveBuildReservation(int targetId)
    {
        if (!JobLists.TryGetValue(targetId, out List<JobShoppingItem> list) || list.Count == 0)
        {
            return false;
        }
        if (!list.Any(e => e.Status != ShoppingItemStatus.InCart && !string.IsNullOrEmpty(e.PartId) && e.Quantity > 0))
        {
            return false;
        }
        if (IsRigBuildId(targetId))
        {
            return true;
        }
        Job job = FindJobById(targetId);
        return IsActiveJob(job);
    }

    public static List<ActiveBuildOption> GetActiveBenchBuildOptions(ComputerSave currentComputer = null)
    {
        RefreshDeliveryStatuses();
        PruneStaleBuildBindings();
        List<ActiveBuildOption> options = new();
        int focusedId = ResolveEffectiveFreeBuildFocusId(currentComputer);

        foreach (KeyValuePair<int, List<JobShoppingItem>> kv in JobLists)
        {
            int targetId = kv.Key;
            bool isFreeBuild = IsRigBuildId(targetId);
            Job job = null;
            if (!isFreeBuild)
            {
                job = FindJobById(targetId);
                if (!IsActiveJob(job) || job.GetJobType() != JobDesc.Type.BUILD)
                {
                    continue;
                }
            }

            Dictionary<string, int> byPart = new();
            int total = 0;
            foreach (JobShoppingItem entry in kv.Value)
            {
                if (entry.Status == ShoppingItemStatus.InCart || string.IsNullOrEmpty(entry.PartId) || entry.Quantity <= 0)
                {
                    continue;
                }
                byPart.TryGetValue(entry.PartId, out int cur);
                byPart[entry.PartId] = cur + entry.Quantity;
                total += entry.Quantity;
            }

            if (total <= 0)
            {
                continue;
            }

            ComputerSave boundComp = GetBoundComputerForBuild(targetId);
            bool boundToCurrent = currentComputer != null && boundComp == currentComputer;
            bool boundToOther = currentComputer != null && boundComp != null && boundComp != currentComputer;

            ComputerSave comp = isFreeBuild
                ? (boundComp ?? (targetId == focusedId ? currentComputer : null))
                : (job.GetComputer() ?? boundComp ?? (targetId == focusedId ? currentComputer : null));

            int remaining = 0;
            foreach (KeyValuePair<string, int> pkv in byPart)
            {
                int installed = comp != null
                    ? comp.GetAllParts().Count(p => p != null && p.GetPartId() == pkv.Key)
                    : 0;
                remaining += Mathf.Max(0, pkv.Value - installed);
            }

            // Hide builds already completed on a different PC so they don't clutter the switcher
            if (boundToOther && remaining == 0)
            {
                continue;
            }

            string label = isFreeBuild
                ? (targetId == RigBuildReservationId ? "Free Build" : $"Free #{-targetId}")
                : $"#{targetId}";

            options.Add(new ActiveBuildOption
            {
                BuildId = targetId,
                Label = label,
                RemainingCount = remaining,
                TotalCount = total,
                IsBoundToCurrentPc = boundToCurrent,
                IsBoundToOtherPc = boundToOther
            });
        }

        return options
            .OrderBy(o => IsRigBuildId(o.BuildId) ? 1 : 0)
            .ThenByDescending(o => o.IsBoundToCurrentPc)
            .ThenBy(o => o.IsBoundToOtherPc)
            .ThenBy(o => IsRigBuildId(o.BuildId) ? -o.BuildId : o.BuildId)
            .ToList();
    }

    public static void ClearRigBuildReservations(int targetId = RigBuildReservationId)
    {
        UnbindBuild(targetId);
        if (JobLists.Remove(targetId))
        {
            NotifyChanged();
        }
    }

    public sealed class InventoryReservation
    {
        public int JobId;
        public string JobLabel;
        public bool IsForCurrentJob;
        public bool IsOriginalPart;
    }

    /// <summary>
    /// Computes per-PartInstance reservations for an inventory list:
    /// 1) Original unlocked working parts removed from active workshop jobs' PCs (matched by exact PartInstance reference
    ///    against job.GetStartComputer(), matching how ComputerSave.GetNewParts determines $0-budget parts).
    /// 2) Ordered/Delivered shopping list items not yet installed on their target job's PC
    ///    (plus Rig Designer non-job build tags under RigBuildReservationId).
    /// Prioritizes assigning available copies to currentJobId (or non-job build) first.
    /// </summary>
    public static Dictionary<PartInstance, InventoryReservation> BuildInventoryReservations(
        int currentJobId,
        IList<PartInstance> items,
        ComputerSave currentComputer = null)
    {
        Dictionary<PartInstance, InventoryReservation> result = new();
        if (items == null || items.Count == 0)
        {
            return result;
        }

        // Pass 0: Original unlocked working parts from active workshop jobs (ACCEPTED / FINISHED)
        CareerStatus career = CareerStatus.Get();
        if (career != null)
        {
            List<Job> workshopJobs = career.GetJobs()
                .Where(j => j != null &&
                            j.GetJobType() != JobDesc.Type.MESSAGE &&
                            (j.GetStatus() == Job.Status.ACCEPTED || j.GetStatus() == Job.Status.FINISHED))
                .OrderByDescending(j => currentJobId != 0 && j.GetId() == currentJobId)
                .ThenByDescending(j => j.GetId())
                .ToList();

            foreach (Job job in workshopJobs)
            {
                ComputerSave startPc = job.GetStartComputer();
                if (startPc == null)
                {
                    continue;
                }

                HashSet<PartInstance> startParts = new(startPc.GetAllParts().Where(p => p != null));
                if (startParts.Count == 0)
                {
                    continue;
                }

                int jobId = job.GetId();
                string jobLabel = GetJobShortLabel(job);
                bool isCurrent = currentJobId != 0 && jobId == currentJobId;

                foreach (PartInstance pi in items)
                {
                    if (pi == null || pi.IsBroken() || pi.GetJobId() != 0 || result.ContainsKey(pi))
                    {
                        continue;
                    }

                    if (startParts.Contains(pi))
                    {
                        result[pi] = new InventoryReservation
                        {
                            JobId = jobId,
                            JobLabel = jobLabel,
                            IsForCurrentJob = isCurrent,
                            IsOriginalPart = true
                        };
                    }
                }
            }
        }

        if (JobLists.Count == 0)
        {
            return result;
        }

        RefreshDeliveryStatuses();
        PruneStaleBuildBindings();

        bool workingOnFreeBuildPc = currentComputer != null && currentJobId == 0;
        int effectiveCurrentId = workingOnFreeBuildPc ? ResolveEffectiveFreeBuildFocusId(currentComputer) : currentJobId;

        // Build remaining needed counts per (jobId -> partId -> count)
        Dictionary<int, Dictionary<string, int>> neededByJob = new();
        foreach (KeyValuePair<int, List<JobShoppingItem>> kv in JobLists)
        {
            int jobId = kv.Key;
            bool isRigBuild = IsRigBuildId(jobId);
            ComputerSave boundComp = GetBoundComputerForBuild(jobId);
            ComputerSave comp = null;

            if (isRigBuild)
            {
                comp = boundComp ?? ((workingOnFreeBuildPc && jobId == effectiveCurrentId) ? currentComputer : null);
            }
            else
            {
                Job job = FindJobById(jobId);
                if (!IsActiveJob(job))
                {
                    continue;
                }
                comp = job.GetComputer() ?? boundComp ?? ((workingOnFreeBuildPc && jobId == effectiveCurrentId) ? currentComputer : null);
            }

            Dictionary<string, int> byPart = new();
            foreach (JobShoppingItem entry in kv.Value)
            {
                if (entry.Status == ShoppingItemStatus.InCart || string.IsNullOrEmpty(entry.PartId))
                {
                    continue;
                }

                byPart.TryGetValue(entry.PartId, out int cur);
                byPart[entry.PartId] = cur + entry.Quantity;
            }

            Dictionary<string, int> remaining = new();
            foreach (KeyValuePair<string, int> pkv in byPart)
            {
                int installed = comp != null
                    ? comp.GetAllParts().Count(p => p != null && p.GetPartId() == pkv.Key)
                    : 0;
                int left = pkv.Value - installed;
                if (left > 0)
                {
                    remaining[pkv.Key] = left;
                }
            }

            if (remaining.Count > 0)
            {
                neededByJob[jobId] = remaining;
            }
        }

        if (neededByJob.Count == 0)
        {
            return result;
        }

        // Prefer assigning new (non-broken, non-customer-owned, non-original-part) parts first, then used parts
        List<PartInstance> eligible = items
            .Where(p => p != null && !p.IsBroken() && p.GetJobId() == 0 && !result.ContainsKey(p))
            .OrderByDescending(p => p.IsNew())
            .ToList();

        // Pass 1: Current job (or current non-job Rig Build PC) gets first dibs
        if (effectiveCurrentId != 0 && neededByJob.TryGetValue(effectiveCurrentId, out Dictionary<string, int> currentNeeds))
        {
            string curLabel = IsRigBuildId(effectiveCurrentId)
                ? (effectiveCurrentId == RigBuildReservationId ? "RIG BUILD" : $"RIG BUILD #{-effectiveCurrentId}")
                : GetJobShortLabel(FindJobById(effectiveCurrentId));
            foreach (PartInstance pi in eligible)
            {
                string partId = pi.GetPartId();
                if (currentNeeds.TryGetValue(partId, out int left) && left > 0)
                {
                    result[pi] = new InventoryReservation
                    {
                        JobId = effectiveCurrentId,
                        JobLabel = curLabel,
                        IsForCurrentJob = true
                    };
                    currentNeeds[partId] = left - 1;
                }
            }
        }

        // Pass 2: Other active jobs & Rig Build tags
        foreach (KeyValuePair<int, Dictionary<string, int>> kv in neededByJob)
        {
            int jobId = kv.Key;
            if (jobId == effectiveCurrentId)
            {
                continue;
            }

            string label = IsRigBuildId(jobId)
                ? (jobId == RigBuildReservationId ? "RIG BUILD" : $"RIG BUILD #{-jobId}")
                : GetJobShortLabel(FindJobById(jobId));
            Dictionary<string, int> otherNeeds = kv.Value;

            foreach (PartInstance pi in eligible)
            {
                if (result.ContainsKey(pi))
                {
                    continue;
                }

                string partId = pi.GetPartId();
                if (otherNeeds.TryGetValue(partId, out int left) && left > 0)
                {
                    result[pi] = new InventoryReservation
                    {
                        JobId = jobId,
                        JobLabel = label,
                        IsForCurrentJob = false
                    };
                    otherNeeds[partId] = left - 1;
                }
            }
        }

        return result;
    }

    // --- Sidecar JSON persistence ---

    public static string GetSidecarPath(string savePath)
    {
        if (string.IsNullOrEmpty(savePath))
        {
            return null;
        }
        return savePath + ".pcbsjs.json";
    }

    public static void SaveToSidecar(string savePath)
    {
        try
        {
            string sidecar = GetSidecarPath(savePath);
            if (string.IsNullOrEmpty(sidecar))
            {
                return;
            }

            PruneInactiveJobs();
            string json = SerializeToJson();
            File.WriteAllText(sidecar, json, Encoding.UTF8);
            Plugin.Logger?.LogInfo($"Saved shopping lists to {sidecar} ({JobLists.Count} jobs).");
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to save shopping list sidecar: {ex}");
        }
    }

    public static void LoadFromSidecar(string savePath)
    {
        try
        {
            Clear();
            string sidecar = GetSidecarPath(savePath);
            if (string.IsNullOrEmpty(sidecar) || !File.Exists(sidecar))
            {
                return;
            }

            string json = File.ReadAllText(sidecar, Encoding.UTF8);
            DeserializeFromJson(json);
            RefreshDeliveryStatuses();
            Plugin.Logger?.LogInfo($"Loaded shopping lists from {sidecar} ({JobLists.Count} jobs).");
            NotifyChanged();
        }
        catch (Exception ex)
        {
            Plugin.Logger?.LogError($"Failed to load shopping list sidecar: {ex}");
        }
    }

    private static string HotReloadSnapshotPath => Path.Combine(Path.GetTempPath(), "pcbsjs_hotreload_state.json");

    public static void SaveHotReloadSnapshot()
    {
        try
        {
            if (JobLists.Count == 0 && JobWillItRunSpecs.Count == 0)
            {
                if (File.Exists(HotReloadSnapshotPath)) File.Delete(HotReloadSnapshotPath);
                return;
            }
            File.WriteAllText(HotReloadSnapshotPath, SerializeToJson(), Encoding.UTF8);
        }
        catch { }
    }

    public static void TryLoadOnStartupOrHotReload()
    {
        try
        {
            if (File.Exists(HotReloadSnapshotPath))
            {
                string json = File.ReadAllText(HotReloadSnapshotPath, Encoding.UTF8);
                File.Delete(HotReloadSnapshotPath);
                Clear();
                DeserializeFromJson(json);
                RefreshDeliveryStatuses();
                Plugin.Logger?.LogInfo($"Restored hot-reload shopping list snapshot ({JobLists.Count} jobs).");
                NotifyChanged();
                return;
            }
        }
        catch { }

        TryLoadCurrentSaveSidecar();
    }

    public static void TryLoadCurrentSaveSidecar()
    {
        try
        {
            LevelLoadPersistency persist = UnityEngine.Object.FindObjectOfType<LevelLoadPersistency>();
            string saveName = persist?.SaveName;
            if (!string.IsNullOrEmpty(saveName))
            {
                LoadFromSidecar(saveName);
            }
        }
        catch
        {
            // Ignore if LevelLoadPersistency is not initialized yet (e.g. main menu)
        }
    }

    private static string SerializeToJson()
    {
        StringBuilder sb = new();
        sb.Append("{\"version\":1,\"jobs\":[");
        bool firstJob = true;
        foreach (KeyValuePair<int, List<JobShoppingItem>> kv in JobLists)
        {
            if (kv.Value.Count == 0) continue;
            if (!firstJob) sb.Append(',');
            firstJob = false;

            sb.Append("{\"jobId\":").Append(kv.Key).Append(",\"items\":[");
            bool firstItem = true;
            foreach (JobShoppingItem item in kv.Value)
            {
                if (!firstItem) sb.Append(',');
                firstItem = false;
                sb.Append("{\"partId\":\"").Append(EscapeJson(item.PartId)).Append("\"")
                  .Append(",\"qty\":").Append(item.Quantity)
                  .Append(",\"cost\":").Append(item.UnitCost)
                  .Append(",\"status\":").Append((int)item.Status)
                  .Append(",\"deliveryDay\":").Append(item.ExpectedDeliveryDay)
                  .Append('}');
            }
            sb.Append("]}");
        }
        sb.Append("],\"willItRunSpecs\":[");
        bool firstSpec = true;
        foreach (KeyValuePair<int, WillItRunSpecSnapshot> kv in JobWillItRunSpecs)
        {
            if (kv.Value == null) continue;
            if (!firstSpec) sb.Append(',');
            firstSpec = false;

            WillItRunSpecSnapshot spec = kv.Value;
            sb.Append("{\"specJobId\":").Append(kv.Key)
              .Append(",\"game\":\"").Append(EscapeJson(spec.GameName)).Append("\"")
              .Append(",\"spec\":\"").Append(EscapeJson(spec.SpecLabel)).Append("\"")
              .Append(",\"ram\":\"").Append(EscapeJson(spec.Ram)).Append("\"")
              .Append(",\"vram\":\"").Append(EscapeJson(spec.Vram)).Append("\"")
              .Append(",\"storage\":\"").Append(EscapeJson(spec.Storage)).Append("\"")
              .Append(",\"cpu\":\"").Append(EscapeJson(spec.Cpu)).Append("\"")
              .Append(",\"gpu\":\"").Append(EscapeJson(spec.Gpu)).Append("\"")
              .Append('}');
        }
        sb.Append("]}");
        return sb.ToString();
    }

    private static string EscapeJson(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");
    }

    private static void DeserializeFromJson(string json)
    {
        if (string.IsNullOrEmpty(json)) return;

        int specsSectionIdx = json.IndexOf("\"willItRunSpecs\":[", StringComparison.Ordinal);
        int jobsLimit = specsSectionIdx >= 0 ? specsSectionIdx : json.Length;

        int pos = 0;
        while (pos < jobsLimit)
        {
            int jobIdIdx = json.IndexOf("\"jobId\":", pos, StringComparison.Ordinal);
            if (jobIdIdx < 0 || jobIdIdx >= jobsLimit) break;

            int jobId = ReadInt(json, jobIdIdx + 8);
            int itemsStart = json.IndexOf("\"items\":[", jobIdIdx, StringComparison.Ordinal);
            if (itemsStart < 0 || itemsStart >= jobsLimit) break;

            int itemsEnd = json.IndexOf("]}", itemsStart, StringComparison.Ordinal);
            if (itemsEnd < 0 || itemsEnd >= jobsLimit) break;

            List<JobShoppingItem> items = new();
            int itemPos = itemsStart + 9;
            while (itemPos < itemsEnd)
            {
                int partIdx = json.IndexOf("\"partId\":\"", itemPos, StringComparison.Ordinal);
                if (partIdx < 0 || partIdx >= itemsEnd) break;

                string partId = ReadString(json, partIdx + 10, out int afterStr);
                int qtyIdx = json.IndexOf("\"qty\":", afterStr, StringComparison.Ordinal);
                int costIdx = json.IndexOf("\"cost\":", qtyIdx, StringComparison.Ordinal);
                int statusIdx = json.IndexOf("\"status\":", costIdx, StringComparison.Ordinal);
                int dayIdx = json.IndexOf("\"deliveryDay\":", statusIdx, StringComparison.Ordinal);
                if (qtyIdx < 0 || costIdx < 0 || statusIdx < 0 || dayIdx < 0 || dayIdx >= itemsEnd) break;

                items.Add(new JobShoppingItem
                {
                    PartId = partId,
                    Quantity = Math.Max(1, ReadInt(json, qtyIdx + 6)),
                    UnitCost = ReadInt(json, costIdx + 7),
                    Status = (ShoppingItemStatus)ReadInt(json, statusIdx + 9),
                    ExpectedDeliveryDay = ReadInt(json, dayIdx + 14)
                });

                int nextObj = json.IndexOf('}', dayIdx);
                itemPos = nextObj >= 0 ? nextObj + 1 : itemsEnd;
            }

            if (items.Count > 0)
            {
                JobLists[jobId] = items;
            }

            pos = itemsEnd + 2;
        }

        if (specsSectionIdx >= 0)
        {
            int specPos = specsSectionIdx + 18;
            while (specPos < json.Length)
            {
                int idIdx = json.IndexOf("\"specJobId\":", specPos, StringComparison.Ordinal);
                if (idIdx < 0) break;

                int specJobId = ReadInt(json, idIdx + 12);
                int gameIdx = json.IndexOf("\"game\":\"", idIdx, StringComparison.Ordinal);
                if (gameIdx < 0) break;
                string game = ReadString(json, gameIdx + 8, out int afterGame);

                int specIdx = json.IndexOf("\"spec\":\"", afterGame, StringComparison.Ordinal);
                if (specIdx < 0) break;
                string specLabel = ReadString(json, specIdx + 8, out int afterSpec);

                int ramIdx = json.IndexOf("\"ram\":\"", afterSpec, StringComparison.Ordinal);
                if (ramIdx < 0) break;
                string ram = ReadString(json, ramIdx + 7, out int afterRam);

                int vramIdx = json.IndexOf("\"vram\":\"", afterRam, StringComparison.Ordinal);
                if (vramIdx < 0) break;
                string vram = ReadString(json, vramIdx + 8, out int afterVram);

                int storageIdx = json.IndexOf("\"storage\":\"", afterVram, StringComparison.Ordinal);
                if (storageIdx < 0) break;
                string storage = ReadString(json, storageIdx + 11, out int afterStorage);

                int cpuIdx = json.IndexOf("\"cpu\":\"", afterStorage, StringComparison.Ordinal);
                if (cpuIdx < 0) break;
                string cpu = ReadString(json, cpuIdx + 7, out int afterCpu);

                int gpuIdx = json.IndexOf("\"gpu\":\"", afterCpu, StringComparison.Ordinal);
                if (gpuIdx < 0) break;
                string gpu = ReadString(json, gpuIdx + 7, out int afterGpu);

                JobWillItRunSpecs[specJobId] = new WillItRunSpecSnapshot
                {
                    GameName = game,
                    SpecLabel = specLabel,
                    Ram = ram,
                    Vram = vram,
                    Storage = storage,
                    Cpu = cpu,
                    Gpu = gpu
                };

                int nextObj = json.IndexOf('}', afterGpu);
                specPos = nextObj >= 0 ? nextObj + 1 : json.Length;
            }
        }
    }

    private static int ReadInt(string s, int start)
    {
        int i = start;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
        int end = i;
        if (end < s.Length && s[end] == '-') end++;
        while (end < s.Length && char.IsDigit(s[end])) end++;
        return int.TryParse(s.Substring(i, end - i), out int val) ? val : 0;
    }

    private static string ReadString(string s, int start, out int endPos)
    {
        StringBuilder sb = new();
        int i = start;
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '\\' && i < s.Length)
            {
                sb.Append(s[i++]);
            }
            else if (c == '"')
            {
                break;
            }
            else
            {
                sb.Append(c);
            }
        }
        endPos = i;
        return sb.ToString();
    }
}

[HarmonyPatch(typeof(SaveLoadSystem), "CreateSaveGame")]
internal static class SaveGameSidecarPatch
{
    private static void Postfix(string __result)
    {
        if (!string.IsNullOrEmpty(__result))
        {
            ShoppingListStore.SaveToSidecar(__result);
        }
    }
}

[HarmonyPatch(typeof(SaveLoadSystem), nameof(SaveLoadSystem.LoadGame))]
internal static class LoadGameSidecarPatch
{
    private static void Postfix(string name)
    {
        if (!string.IsNullOrEmpty(name))
        {
            ShoppingListStore.LoadFromSidecar(name);
        }
    }
}
