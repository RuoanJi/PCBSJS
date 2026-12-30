using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PCBSJS;

internal enum SwapRole
{
    TargetUnmet,
    TargetMet,
    Collateral
}

internal sealed class SwappablePartRow
{
    public string SlotLabel;
    public PartDesc.Type PartType;
    public SwapRole Role;
    public bool IsCollateral => Role == SwapRole.Collateral;
    public bool ReplacementOptional;
    public bool IsFreeRemoval;
    public string OriginalPartName;
    public int OriginalCount;
    public int KeepValue;
    public PartDesc RecommendedPart;
    public int RecommendedQuantity;
    public int SwapCost;
    public string Note;
}

internal sealed class KeptInPcEntry
{
    public string SlotLabel;
    public string OriginalPartName;
    public int KeepValue;
    public string Reason;
}

internal sealed class JobSwapReport
{
    public int JobId;
    public int Budget;
    public int BudgetWithGrace;
    public int PlannedCost;
    public int RemainingBudget;
    public int RemainingBudgetWithGrace;
    public bool ExceedsBudget;
    public List<SwappablePartRow> Rows = new();
    public List<KeptInPcEntry> KeptParts = new();
    public List<string> BrandRequirements = new();
    public int BenchmarkTarget;
    public int ProjectedBenchmarkScore;
    public int TotalKeepValue;
    public int TotalCollateralKeepValue;
    public int TotalRecommendedSwapCost;
    public string FailureReason;
    public bool HasAnyUnlockedParts => Rows.Count > 0 || KeptParts.Count > 0;
}

internal static class JobSwapAnalyzer
{
    // Reflection caches for internal game types & private objective fields
    private static readonly FieldInfo UpgradePartTypeField = AccessTools.Field(typeof(UpgradePartObjective), "m_partType");
    private static readonly FieldInfo UpgradeRefPartField = AccessTools.Field(typeof(UpgradePartObjective), "m_refPart");
    private static readonly FieldInfo UpgradeRefGbField = AccessTools.Field(typeof(UpgradePartObjective), "m_refGB");
    private static readonly FieldInfo UpgradeMinRamRatingField = AccessTools.Field(typeof(UpgradePartObjective), "m_minRamRating");

    private static readonly FieldInfo RamTargetField = AccessTools.Field(typeof(RamObjective), "m_target");
    private static readonly FieldInfo StorageTargetField = AccessTools.Field(typeof(StorageObjective), "m_target");
    private static readonly FieldInfo InstallPartIdField = AccessTools.Field(typeof(InstallPartObjective), "m_partId");
    private static readonly FieldInfo InstallPartCountField = AccessTools.Field(typeof(InstallPartObjective), "m_numberToInstall");
    private static readonly FieldInfo BrandManufacturerField = AccessTools.Field(typeof(UseBrandObjective), "m_manufacturer");
    private static readonly FieldInfo BrandCountField = AccessTools.Field(typeof(UseBrandObjective), "m_numberOfParts");

    private static readonly Type MoboDescType = AccessTools.TypeByName("PartDescMotherboard");
    private static readonly FieldInfo MoboSocketField = MoboDescType != null ? AccessTools.Field(MoboDescType, "m_socket") : null;
    private static readonly FieldInfo MoboRamTypeField = MoboDescType != null ? AccessTools.Field(MoboDescType, "m_ramType") : null;
    private static readonly FieldInfo MoboSliField = MoboDescType != null ? AccessTools.Field(MoboDescType, "m_supportSLI") : null;
    private static readonly FieldInfo MoboCfField = MoboDescType != null ? AccessTools.Field(MoboDescType, "m_supportCrossfire") : null;

    private static readonly Type StorageDescType = AccessTools.TypeByName("PartDescStorage");
    private static readonly FieldInfo StorageSizeGbField = StorageDescType != null ? AccessTools.Field(StorageDescType, "m_sizeGb") : null;

    private static readonly Type CaseDescType = AccessTools.TypeByName("PartDescCase");
    private static readonly FieldInfo CaseMaxGpuLengthField = CaseDescType != null ? AccessTools.Field(CaseDescType, "m_maxGPULength") : null;

    private sealed class RamCand
    {
        public bool IsKeepOriginal;
        public PartDesc Part;
        public int Qty;
        public int Cost;
        public int Keep;
        public string Note;
        public int[] BrandCounts;
    }

    private sealed class CpuCand
    {
        public bool IsKeepOriginal;
        public PartDesc Part;
        public CpuSocket Socket;
        public int Score;
        public int Cost;
        public int Keep;
        public int Watts;
        public string Note;
        public int[] BrandCounts;
    }

    private sealed class GpuCand
    {
        public bool IsKeepOriginal;
        public bool IsDual;
        public bool IsAddSecondToOriginal;
        public bool IsSwapSecondMatching;
        public bool IsFreeRemoveExtra;
        public bool NeedsSli;
        public bool NeedsCrossfire;
        public PartDesc Part;
        public int Qty = 1;
        public int Score;
        public int Cost;
        public int Keep;
        public int Watts;
        public string Note;
        public int[] BrandCounts;
        public PartInstance KeptUnlockedGpu;
        public List<PartInstance> RemovedUnlockedGpus;
    }

    private sealed class SecondaryOption
    {
        public bool IsKeepOriginal;
        public bool IsFreeRemoval;
        public PartDesc Part;
        public int Qty;
        public int Cost;
        public int Keep;
        public string Note;
        public int[] BrandCounts;
    }

    private sealed class SecondarySlot
    {
        public string SlotLabel;
        public PartDesc.Type PartType;
        public SwapRole BaseRole;
        public string OriginalPartName;
        public int OriginalCount;
        public int KeepValue;
        public List<SecondaryOption> Options = new();
    }

    private sealed class SocketBundle
    {
        public CpuSocket Socket;
        public PartDesc CheapestMobo;
        public Dictionary<int, PartDesc> BrandMobos = new();
        public PartDesc CheapestCfMobo;
        public Dictionary<int, PartDesc> BrandCfMobos = new();
        public PartDesc CheapestSliMobo;
        public Dictionary<int, PartDesc> BrandSliMobos = new();
        public PartDesc CheapestCooler;
        public Dictionary<int, PartDesc> BrandCoolers = new();
        public bool OrigCoolerFits;
    }

    private sealed class SolverSolution
    {
        public bool WithinGrace;
        public bool WithinStrict;
        public int TotalKeep;
        public int TotalCost;
        public int CombinedBenchScore;
        public int PeakWatts;
        public RamCand Ram;
        public CpuCand Cpu;
        public GpuCand Gpu;
        public List<SecondarySlot> SecondarySlots;
        public SecondaryOption[] SecondaryChoices;
    }

    public static bool CanAnalyzeJob(Job job)
    {
        if (job == null)
        {
            return false;
        }

        JobDesc.Type jobType = job.GetJobType();
        if (jobType == JobDesc.Type.MESSAGE || jobType == JobDesc.Type.BUILD)
        {
            return false;
        }

        ComputerSave startPc = job.GetStartComputer();
        if (startPc == null)
        {
            return false;
        }

        return startPc.GetAllParts().Any(IsKeepableUnlockedPart);
    }

    public static JobSwapReport Analyze(Job job)
    {
        JobSwapReport report = new();
        if (job == null)
        {
            return report;
        }

        report.JobId = job.GetId();
        report.Budget = job.GetBudget();
        int gracePct = CareerConstants.s_budgetGracePercentage;
        report.BudgetWithGrace = report.Budget > 0 ? report.Budget * (100 + gracePct) / 100 : 0;
        report.PlannedCost = ShoppingListStore.GetPlannedCostForJob(report.JobId);
        report.RemainingBudget = report.Budget > 0 ? report.Budget - report.PlannedCost : 0;
        report.RemainingBudgetWithGrace = report.Budget > 0 ? report.BudgetWithGrace - report.PlannedCost : 0;

        ComputerSave startPc = job.GetStartComputer();
        if (startPc == null)
        {
            return report;
        }

        List<PartInstance> unlocked = startPc.GetAllParts().Where(IsKeepableUnlockedPart).ToList();
        if (unlocked.Count == 0)
        {
            return report;
        }

        // Gather objective metadata
        HashSet<PartDesc.Type> unmetTargetTypes = new();
        HashSet<PartDesc.Type> metTargetTypes = new();
        Dictionary<PartDesc.Type, UpgradePartObjective> upgradeObjectives = new();
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installPartObjectives = new();
        int? ramTargetGb = null;
        bool ramRequiredUnmet = false;
        int? storageTargetGb = null;
        int? benchmarkTarget = null;
        bool requiresAioCooler = false;
        bool requiresDoubleGpu = false;
        ProgramRequirementsDesc canPlayReq = null;
        Dictionary<string, int> brandRequirements = new(StringComparer.OrdinalIgnoreCase);

        foreach (Objective obj in job.GetObjectives())
        {
            if (obj == null) continue;

            if (obj is UpgradePartObjective upgObj)
            {
                PartDesc.Type pt = GetUpgradePartType(upgObj);
                unmetTargetTypes.Add(pt);
                if (pt == PartDesc.Type.GPU) unmetTargetTypes.Add(PartDesc.Type.WATER_COOLED_GPU);
                if (pt == PartDesc.Type.RAM) ramRequiredUnmet = true;
                upgradeObjectives[pt] = upgObj;
            }
            else if (obj is RamObjective ramObj)
            {
                if (RamTargetField?.GetValue(ramObj) is int target && target > 0)
                {
                    ramTargetGb = ramTargetGb.HasValue ? Mathf.Max(ramTargetGb.Value, target) : target;
                    if (SafeGetRamGb(startPc) < target)
                    {
                        unmetTargetTypes.Add(PartDesc.Type.RAM);
                        ramRequiredUnmet = true;
                    }
                    else
                    {
                        metTargetTypes.Add(PartDesc.Type.RAM);
                    }
                }
                else
                {
                    unmetTargetTypes.Add(PartDesc.Type.RAM);
                    ramRequiredUnmet = true;
                }
            }
            else if (obj is StorageObjective stoObj)
            {
                unmetTargetTypes.Add(PartDesc.Type.HDD);
                unmetTargetTypes.Add(PartDesc.Type.SSD);
                unmetTargetTypes.Add(PartDesc.Type.M2);
                if (StorageTargetField?.GetValue(stoObj) is int target && target > 0)
                {
                    storageTargetGb = storageTargetGb.HasValue ? Mathf.Max(storageTargetGb.Value, target) : target;
                }
            }
            else if (obj is DoubleGPUObjective)
            {
                requiresDoubleGpu = true;
                unmetTargetTypes.Add(PartDesc.Type.GPU);
                unmetTargetTypes.Add(PartDesc.Type.WATER_COOLED_GPU);
            }
            else if (obj is InstallPartObjective instObj)
            {
                string partId = InstallPartIdField?.GetValue(instObj) as string;
                PartDesc pd = !string.IsNullOrEmpty(partId) ? PartsDatabase.GetDesc(partId) : null;
                if (pd != null)
                {
                    unmetTargetTypes.Add(pd.m_type);
                    if (pd.m_type == PartDesc.Type.RAM) ramRequiredUnmet = true;
                    int qty = InstallPartCountField?.GetValue(instObj) is int n && n > 0 ? n : 1;
                    installPartObjectives[pd.m_type] = new KeyValuePair<PartDesc, int>(pd, qty);
                }
            }
            else if (obj is BenchmarkScoreObjective benchObj)
            {
                unmetTargetTypes.Add(PartDesc.Type.CPU);
                unmetTargetTypes.Add(PartDesc.Type.GPU);
                unmetTargetTypes.Add(PartDesc.Type.WATER_COOLED_GPU);
                unmetTargetTypes.Add(PartDesc.Type.RAM);
                int target = benchObj.GetTargetScore();
                if (target > 0)
                {
                    benchmarkTarget = benchmarkTarget.HasValue ? Mathf.Max(benchmarkTarget.Value, target) : target;
                }
            }
            else if (obj is CanPlayObjective canPlayObj)
            {
                try
                {
                    string software = canPlayObj.GetSoftware();
                    if (!string.IsNullOrEmpty(software))
                    {
                        canPlayReq = CareerDesc.GetProgramRequirements(software);
                        if (canPlayReq != null)
                        {
                            if (canPlayReq.m_ram > 0)
                            {
                                ramTargetGb = ramTargetGb.HasValue ? Mathf.Max(ramTargetGb.Value, canPlayReq.m_ram) : canPlayReq.m_ram;
                            }
                            if (canPlayReq.m_storage > 0)
                            {
                                storageTargetGb = storageTargetGb.HasValue ? Mathf.Max(storageTargetGb.Value, canPlayReq.m_storage) : canPlayReq.m_storage;
                            }

                            (canPlayReq.Assess(startPc, ProgramRequirementsDesc.Category.CPU) ? metTargetTypes : unmetTargetTypes).Add(PartDesc.Type.CPU);

                            bool gpuMet = canPlayReq.Assess(startPc, ProgramRequirementsDesc.Category.GPU) &&
                                          canPlayReq.Assess(startPc, ProgramRequirementsDesc.Category.VRAM);
                            (gpuMet ? metTargetTypes : unmetTargetTypes).Add(PartDesc.Type.GPU);
                            (gpuMet ? metTargetTypes : unmetTargetTypes).Add(PartDesc.Type.WATER_COOLED_GPU);

                            bool ramMet = canPlayReq.Assess(startPc, ProgramRequirementsDesc.Category.RAM);
                            (ramMet ? metTargetTypes : unmetTargetTypes).Add(PartDesc.Type.RAM);
                            if (!ramMet) ramRequiredUnmet = true;

                            bool storageMet = canPlayReq.Assess(startPc, ProgramRequirementsDesc.Category.Storage);
                            HashSet<PartDesc.Type> stoSet = storageMet ? metTargetTypes : unmetTargetTypes;
                            stoSet.Add(PartDesc.Type.HDD);
                            stoSet.Add(PartDesc.Type.SSD);
                            stoSet.Add(PartDesc.Type.M2);
                        }
                    }
                }
                catch { }
            }
            else if (obj is AIOWaterCooledObjective)
            {
                requiresAioCooler = true;
                unmetTargetTypes.Add(PartDesc.Type.AIR_COOLER);
                unmetTargetTypes.Add(PartDesc.Type.LIQUID_COOLER);
            }
            else if (obj is CustomWaterCooledCPUObjective)
            {
                unmetTargetTypes.Add(PartDesc.Type.AIR_COOLER);
                unmetTargetTypes.Add(PartDesc.Type.LIQUID_COOLER);
                unmetTargetTypes.Add(PartDesc.Type.GPU);
                unmetTargetTypes.Add(PartDesc.Type.WATER_COOLED_GPU);
            }
            else if (obj is UseBrandObjective brandObj)
            {
                string mfr = BrandManufacturerField?.GetValue(brandObj) as string;
                if (!string.IsNullOrEmpty(mfr))
                {
                    int count = BrandCountField?.GetValue(brandObj) is int c && c > 0 ? c : 1;
                    if (!brandRequirements.TryGetValue(mfr, out int existing) || count > existing)
                    {
                        brandRequirements[mfr] = count;
                    }
                }
            }
        }

        foreach (KeyValuePair<string, int> kv in brandRequirements)
        {
            report.BrandRequirements.Add(kv.Value > 1 ? $"{kv.Key} ×{kv.Value}" : kv.Key);
        }

        SwapRole ResolveRole(PartDesc.Type pt)
        {
            if (unmetTargetTypes.Contains(pt)) return SwapRole.TargetUnmet;
            if (metTargetTypes.Contains(pt)) return SwapRole.TargetMet;
            return SwapRole.Collateral;
        }

        // Apply already-planned (InCart / Ordered / Delivered) items for this job onto basePc so Re-run shrinks cleanly to RemainingBudget
        ComputerSave basePc = SafeClone(startPc);
        bool cpuCommitted = false;
        bool moboCommitted = false;
        bool coolerCommitted = false;
        bool ramCommitted = false;
        bool psuCommitted = false;
        bool storageCommitted = false;
        int committedGpuCount = 0;
        int committedStorageCount = 0;
        int committedStorageGb = 0;
        HashSet<PartDesc.Type> committedOtherTypes = new();
        List<PartDesc> plannedRamParts = new();
        Dictionary<string, int> remainingBrandDict = new(brandRequirements, StringComparer.OrdinalIgnoreCase);

        List<JobShoppingItem> plannedItems = ShoppingListStore.GetItemsForJob(report.JobId);
        foreach (JobShoppingItem item in plannedItems)
        {
            if (item == null || item.Quantity <= 0 || string.IsNullOrEmpty(item.PartId)) continue;
            PartDesc pd = PartsDatabase.GetDesc(item.PartId);
            if (pd == null) continue;

            // Credit newly planned parts toward UseBrandObjective (game counts only newly installed parts)
            if (!string.IsNullOrEmpty(pd.m_manufacturer) && remainingBrandDict.TryGetValue(pd.m_manufacturer, out int remBrand))
            {
                remainingBrandDict[pd.m_manufacturer] = Mathf.Max(0, remBrand - item.Quantity);
            }

            switch (pd.m_type)
            {
                case PartDesc.Type.CPU:
                    basePc.cpuID = new PartInstance(pd.m_id);
                    cpuCommitted = true;
                    break;
                case PartDesc.Type.MOTHERBOARD:
                    basePc.motherboardID = new PartInstance(pd.m_id);
                    moboCommitted = true;
                    break;
                case PartDesc.Type.AIR_COOLER:
                case PartDesc.Type.LIQUID_COOLER:
                case PartDesc.Type.CPU_BLOCK:
                    basePc.cpuCoolerID = new PartInstance(pd.m_id);
                    coolerCommitted = true;
                    break;
                case PartDesc.Type.GPU:
                case PartDesc.Type.WATER_COOLED_GPU:
                    for (int q = 0; q < item.Quantity; q++)
                    {
                        if (basePc.pciSlots == null)
                        {
                            basePc.pciSlots = new PartInstance[2];
                        }
                        else if (committedGpuCount >= basePc.pciSlots.Length)
                        {
                            PartInstance[] expanded = new PartInstance[committedGpuCount + 1];
                            Array.Copy(basePc.pciSlots, expanded, basePc.pciSlots.Length);
                            basePc.pciSlots = expanded;
                        }

                        int targetSlot = -1;
                        int skippedUnlocked = 0;
                        for (int s = 0; s < basePc.pciSlots.Length; s++)
                        {
                            if (basePc.pciSlots[s] == null || basePc.pciSlots[s].GetJobId() == 0)
                            {
                                if (skippedUnlocked == committedGpuCount)
                                {
                                    targetSlot = s;
                                    break;
                                }
                                skippedUnlocked++;
                            }
                        }
                        if (targetSlot >= 0)
                        {
                            basePc.pciSlots[targetSlot] = new PartInstance(pd.m_id);
                        }
                        committedGpuCount++;
                    }
                    break;
                case PartDesc.Type.RAM:
                    for (int q = 0; q < item.Quantity; q++) plannedRamParts.Add(pd);
                    ramCommitted = true;
                    break;
                case PartDesc.Type.PSU:
                    basePc.psuID = new PartInstance(pd.m_id);
                    psuCommitted = true;
                    break;
                case PartDesc.Type.HDD:
                case PartDesc.Type.SSD:
                case PartDesc.Type.M2:
                    storageCommitted = true;
                    committedStorageCount += item.Quantity;
                    committedStorageGb += GetStorageSizeGb(pd) * item.Quantity;
                    break;
                default:
                    committedOtherTypes.Add(pd.m_type);
                    break;
            }
        }

        if (plannedRamParts.Count > 0 && basePc.ramSlots != null)
        {
            int idx = 0;
            for (int i = 0; i < basePc.ramSlots.Length; i++)
            {
                if (basePc.ramSlots[i] != null && basePc.ramSlots[i].GetJobId() != 0) continue;
                basePc.ramSlots[i] = idx < plannedRamParts.Count ? new PartInstance(plannedRamParts[idx++].m_id) : null;
            }
        }

        List<string> activeBrands = remainingBrandDict.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
        int[] requiredBrandCounts = activeBrands.Select(b => remainingBrandDict[b]).ToArray();
        int brandDim = activeBrands.Count;

        // All new parts currently available in Shop, ordered by price ascending
        CareerStatus career = CareerStatus.Get();
        List<PartDesc> shopParts = PartsDatabase.GetAllParts()
            .Where(p => p != null && p.m_inShop && p.m_price > 0 && !p.IsOneTimePurchase() && (career == null || career.IsAvailableInShop(p)))
            .OrderBy(p => p.m_price)
            .ToList();

        // Partition remaining uncommitted unlocked parts by slot
        PartInstance unlockedCpu = cpuCommitted ? null : unlocked.FirstOrDefault(p => p.GetPart().m_type == PartDesc.Type.CPU);
        PartInstance unlockedMobo = moboCommitted ? null : unlocked.FirstOrDefault(p => p.GetPart().m_type == PartDesc.Type.MOTHERBOARD);
        PartInstance unlockedCooler = coolerCommitted ? null : unlocked.FirstOrDefault(p =>
            p.GetPart().m_type == PartDesc.Type.AIR_COOLER ||
            p.GetPart().m_type == PartDesc.Type.LIQUID_COOLER ||
            p.GetPart().m_type == PartDesc.Type.CPU_BLOCK);

        List<PartInstance> allUnlockedGpus = unlocked.Where(p =>
            p.GetPart().m_type == PartDesc.Type.GPU || p.GetPart().m_type == PartDesc.Type.WATER_COOLED_GPU).ToList();
        List<PartInstance> unlockedGpus = allUnlockedGpus.Skip(committedGpuCount).ToList();

        List<PartInstance> unlockedRam = ramCommitted ? new List<PartInstance>() : unlocked.Where(p => p.GetPart().m_type == PartDesc.Type.RAM).ToList();
        List<PartInstance> unlockedStorage = storageCommitted ? new List<PartInstance>() : unlocked.Where(p => PartDesc.s_storageTypes.Contains(p.GetPart().m_type)).ToList();
        PartInstance unlockedPsu = psuCommitted ? null : unlocked.FirstOrDefault(p => p.GetPart().m_type == PartDesc.Type.PSU);

        HashSet<PartDesc.Type> handledTypes = new()
        {
            PartDesc.Type.CPU, PartDesc.Type.MOTHERBOARD, PartDesc.Type.AIR_COOLER,
            PartDesc.Type.LIQUID_COOLER, PartDesc.Type.CPU_BLOCK, PartDesc.Type.GPU,
            PartDesc.Type.WATER_COOLED_GPU, PartDesc.Type.RAM, PartDesc.Type.HDD,
            PartDesc.Type.SSD, PartDesc.Type.M2, PartDesc.Type.PSU, PartDesc.Type.CASE_FAN
        };
        List<PartInstance> extraUnlocked = unlocked
            .Where(p => !handledTypes.Contains(p.GetPart().m_type) && !committedOtherTypes.Contains(p.GetPart().m_type))
            .ToList();

        if (unlockedCpu == null && unlockedMobo == null && unlockedCooler == null &&
            unlockedGpus.Count == 0 && unlockedRam.Count == 0 && unlockedStorage.Count == 0 &&
            unlockedPsu == null && extraUnlocked.Count == 0)
        {
            if (benchmarkTarget.HasValue && benchmarkTarget.Value > 0)
            {
                report.BenchmarkTarget = benchmarkTarget.Value;
                report.ProjectedBenchmarkScore = SafeGet3dMarkScore(basePc);
            }
            return report;
        }

        // Re-evaluate mandatory flags against basePc (taking already-committed parts into account)
        if (ramCommitted)
        {
            ramRequiredUnmet = false;
        }
        else if (ramTargetGb.HasValue && SafeGetRamGb(basePc) >= ramTargetGb.Value &&
                 !upgradeObjectives.ContainsKey(PartDesc.Type.RAM) &&
                 !installPartObjectives.ContainsKey(PartDesc.Type.RAM) &&
                 (canPlayReq == null || canPlayReq.Assess(basePc, ProgramRequirementsDesc.Category.RAM)))
        {
            ramRequiredUnmet = false;
        }

        bool cpuMustChange = unlockedCpu != null && (
            upgradeObjectives.ContainsKey(PartDesc.Type.CPU) ||
            installPartObjectives.ContainsKey(PartDesc.Type.CPU) ||
            (canPlayReq != null && !canPlayReq.Assess(basePc, ProgramRequirementsDesc.Category.CPU)));

        bool gpuMustChange = unlockedGpus.Count > 0 && (
            upgradeObjectives.ContainsKey(PartDesc.Type.GPU) ||
            upgradeObjectives.ContainsKey(PartDesc.Type.WATER_COOLED_GPU) ||
            installPartObjectives.ContainsKey(PartDesc.Type.GPU) ||
            installPartObjectives.ContainsKey(PartDesc.Type.WATER_COOLED_GPU) ||
            requiresDoubleGpu ||
            (canPlayReq != null && (!canPlayReq.Assess(basePc, ProgramRequirementsDesc.Category.GPU) || !canPlayReq.Assess(basePc, ProgramRequirementsDesc.Category.VRAM))));

        bool moboMustChange = unlockedMobo != null && (
            upgradeObjectives.ContainsKey(PartDesc.Type.MOTHERBOARD) ||
            installPartObjectives.ContainsKey(PartDesc.Type.MOTHERBOARD));

        bool coolerMustChange = unlockedCooler != null && (
            requiresAioCooler ||
            upgradeObjectives.ContainsKey(unlockedCooler.GetPart().m_type) ||
            installPartObjectives.ContainsKey(unlockedCooler.GetPart().m_type) ||
            installPartObjectives.ContainsKey(PartDesc.Type.AIR_COOLER) ||
            installPartObjectives.ContainsKey(PartDesc.Type.LIQUID_COOLER) ||
            installPartObjectives.ContainsKey(PartDesc.Type.CPU_BLOCK));

        bool psuMustChange = unlockedPsu != null && (
            upgradeObjectives.ContainsKey(PartDesc.Type.PSU) ||
            installPartObjectives.ContainsKey(PartDesc.Type.PSU));

        int lockedStorageCount = startPc.allStorageSlots.Count(s => s != null && s.GetJobId() != 0) + committedStorageCount;
        int lockedStorageGb = startPc.allStorageSlots.Where(s => s != null && s.GetJobId() != 0).Sum(s => GetStorageSizeGb(s.GetPart())) + committedStorageGb;

        bool storageMustChange = unlockedStorage.Count > 0 && (
            PartDesc.s_storageTypes.Any(st => upgradeObjectives.ContainsKey(st) || installPartObjectives.ContainsKey(st)) ||
            (storageTargetGb.HasValue && SafeGetStorageGb(basePc) < storageTargetGb.Value));

        int lockedRamCount = startPc.ramSlots.Count(p => p != null && p.GetJobId() != 0);
        int lockedM2Count = startPc.m2Slots.Count(p => p != null && p.GetJobId() != 0);
        int lockedGpuCount = startPc.pciSlots.Count(p => p != null && p.GetJobId() != 0);
        RAMType? lockedRamType = GetExistingRamType(basePc, onlyLocked: true) ?? (ramCommitted ? GetExistingRamType(basePc, onlyLocked: false) : null);

        bool hasBenchTarget = benchmarkTarget.HasValue && benchmarkTarget.Value > 0;
        int targetBenchScore = hasBenchTarget ? benchmarkTarget.Value : 0;
        if (hasBenchTarget)
        {
            report.BenchmarkTarget = targetBenchScore;
        }

        // Solver budget ceilings (shrunk to remaining budget)
        bool hasBudget = report.Budget > 0;
        int strictCap = hasBudget ? Mathf.Max(0, report.RemainingBudget) : int.MaxValue;
        int graceCap = hasBudget ? Mathf.Max(0, report.RemainingBudgetWithGrace) : int.MaxValue;

        // Pre-build Pareto-optimal compatible shop PSUs (and per-brand Pareto PSUs)
        List<PartDescPSU> paretoPsus = new();
        Dictionary<int, List<PartDescPSU>> brandParetoPsus = new();
        if (unlockedPsu != null)
        {
            PartDesc origPsu = unlockedPsu.GetPart();
            float origPsuQual = origPsu.GetQuality();
            bool psuUpg = upgradeObjectives.ContainsKey(PartDesc.Type.PSU);
            float? minInstallPsuQual = installPartObjectives.TryGetValue(PartDesc.Type.PSU, out KeyValuePair<PartDesc, int> instPsu)
                ? instPsu.Key.GetQuality()
                : null;

            int bestW = 0;
            int[] brandBestW = new int[brandDim];
            for (int b = 0; b < brandDim; b++) brandParetoPsus[b] = new List<PartDescPSU>();

            foreach (PartDesc p in shopParts)
            {
                if (p is not PartDescPSU psu) continue;
                if (psuUpg && psu.GetQuality() <= origPsuQual) continue;
                if (minInstallPsuQual.HasValue && psu.GetQuality() < minInstallPsuQual.Value) continue;
                if (!IsCompatible(psu, basePc)) continue;

                if (psu.m_wattage > bestW)
                {
                    bestW = psu.m_wattage;
                    paretoPsus.Add(psu);
                }
                for (int b = 0; b < brandDim; b++)
                {
                    if (IsBrandMatch(psu, activeBrands[b]) && psu.m_wattage > brandBestW[b])
                    {
                        brandBestW[b] = psu.m_wattage;
                        brandParetoPsus[b].Add(psu);
                    }
                }
            }
        }

        // Pre-build SocketBundles for original socket + cross-socket options (when motherboard is unlocked & uncommitted)
        bool hasExistingDualGpu = basePc.pciSlots != null && basePc.pciSlots.Count(p => p != null) >= 2;
        bool allowDualGpu = requiresDoubleGpu || hasBenchTarget || hasExistingDualGpu;
        CpuSocket origSocket = (basePc.cpuID?.GetPart() as PartDescCPU)?.m_socket ?? CpuSocket.LGA_1151_SKY;
        Dictionary<CpuSocket, SocketBundle> socketBundles = BuildSocketBundles(
            origSocket, unlockedMobo, unlockedCooler, basePc, shopParts,
            lockedRamType, lockedRamCount, lockedM2Count, lockedGpuCount,
            requiresAioCooler, allowDualGpu, upgradeObjectives, installPartObjectives, activeBrands);

        // Pre-build Storage options (independent of CPU/GPU/RAM)
        SecondarySlot storageSlot = BuildStorageSlot(
            unlockedStorage, storageMustChange, startPc, basePc, shopParts,
            storageTargetGb, lockedStorageCount, lockedStorageGb,
            upgradeObjectives, installPartObjectives, activeBrands, ResolveRole);

        // Pre-build Other unlocked slots (all GPUs are handled jointly in BuildGpuCandidates)
        List<SecondarySlot> staticExtraSlots = new();
        foreach (PartInstance extra in extraUnlocked)
        {
            staticExtraSlots.Add(BuildGenericOtherSlot(
                extra, basePc, shopParts, upgradeObjectives, installPartObjectives, activeBrands, ResolveRole));
        }

        // Build RAM candidates
        int ramKeepTotal = unlockedRam.Sum(p => p.GetResaleValue());
        List<RamCand> ramCands = BuildRamCandidates(
            unlockedRam, ramRequiredUnmet, ramKeepTotal, basePc, shopParts,
            ramTargetGb, hasBenchTarget, upgradeObjectives, installPartObjectives, activeBrands);

        // Build GPU candidates jointly across all GPU slots (independent of RAM & CPU)
        List<GpuCand> gpuCands = BuildGpuCandidates(
            unlockedGpus, gpuMustChange, requiresDoubleGpu,
            committedGpuCount, lockedGpuCount, basePc, shopParts,
            hasBenchTarget, canPlayReq, upgradeObjectives, installPartObjectives, activeBrands);

        // Baseline power, motherboard multi-GPU support & PSU info
        int baseCpuWatts = (basePc.cpuID?.GetPart() as PartDescCPU)?.m_wattage ?? 0;
        int baseGpuWatts = basePc.pciSlots != null
            ? basePc.pciSlots.Where(p => p != null).Sum(p => (p.GetPart() as PartDescGPU)?.m_wattage ?? 0)
            : 0;
        int basePsuWatts = (basePc.psuID?.GetPart() as PartDescPSU)?.m_wattage ?? int.MaxValue;
        int baseOtherWatts = Mathf.Max(0, SafeGetPeakConsumption(basePc) - baseCpuWatts - baseGpuWatts);

        PartDesc origMoboDesc = basePc.motherboardID?.GetPart();
        int origMoboGpuSlots = GetMoboGpuSlotCount(origMoboDesc, basePc.pciSlots?.Length ?? 1);
        bool origMoboSupportsSli = GetMoboSupportsSli(origMoboDesc) && origMoboGpuSlots >= 2;
        bool origMoboSupportsCf = GetMoboSupportsCrossfire(origMoboDesc) && origMoboGpuSlots >= 2;

        int moboKeep = unlockedMobo?.GetResaleValue() ?? 0;
        int coolerKeep = unlockedCooler?.GetResaleValue() ?? 0;
        int psuKeep = unlockedPsu?.GetResaleValue() ?? 0;

        SwapRole moboBaseRole = unlockedMobo != null ? ResolveRole(PartDesc.Type.MOTHERBOARD) : SwapRole.Collateral;
        SwapRole coolerBaseRole = unlockedCooler != null ? ResolveRole(unlockedCooler.GetPart().m_type) : SwapRole.Collateral;
        SwapRole psuBaseRole = unlockedPsu != null ? ResolveRole(PartDesc.Type.PSU) : SwapRole.Collateral;

        // Global exact joint search across (RAM, CPU, GPU) × (Mobo, Cooler, PSU, Storage, Extras)
        SolverSolution bestFeasible = null;
        SolverSolution bestFallback = null;

        foreach (RamCand ram in ramCands)
        {
            ComputerSave ramPc = SafeClone(basePc);
            if (!ram.IsKeepOriginal && ram.Part != null)
            {
                ApplyRamToSimPc(ramPc, ram.Part, ram.Qty);
            }

            // Build CPU candidates for this RAM configuration (since RAM affects 3DMark CPU score)
            List<CpuCand> cpuCands = BuildCpuCandidates(
                unlockedCpu, cpuMustChange, origSocket, socketBundles, ramPc, shopParts,
                hasBenchTarget, canPlayReq, upgradeObjectives, installPartObjectives, activeBrands);

            foreach (CpuCand cpu in cpuCands)
            {
                if (!socketBundles.TryGetValue(cpu.Socket, out SocketBundle bundle)) continue;

                // Validate RAM type compatibility if socket changed to a motherboard with a different RAM type
                bool socketChanged = cpu.Socket != origSocket;
                if (socketChanged && bundle.CheapestMobo == null) continue;
                if (socketChanged)
                {
                    RAMType? newMoboRam = GetMoboRamType(bundle.CheapestMobo);
                    RAMType? chosenRamType = !ram.IsKeepOriginal && ram.Part is PartDescRAM rDesc
                        ? rDesc.m_ramType
                        : GetExistingRamType(basePc, onlyLocked: false);
                    if (newMoboRam.HasValue && chosenRamType.HasValue && chosenRamType.Value != newMoboRam.Value) continue;
                }

                // Build socket-dependent Cooler secondary slot once per CPU candidate
                SecondarySlot coolerSlot = BuildCoolerSlot(
                    unlockedCooler, coolerKeep, coolerBaseRole, coolerMustChange || !bundle.OrigCoolerFits,
                    bundle, activeBrands);
                if (coolerSlot != null && coolerSlot.Options.Count == 0) continue;

                foreach (GpuCand gpu in gpuCands)
                {
                    int combinedScore = 0;
                    if (hasBenchTarget)
                    {
                        if (cpu.Score <= 0 || gpu.Score <= 0) continue;
                        combinedScore = (int)(1f / (0.85f / gpu.Score + 0.15f / cpu.Score));
                        if (combinedScore < targetBenchScore) continue;
                    }

                    bool origMoboSupportsGpu = (!gpu.NeedsSli || origMoboSupportsSli) && (!gpu.NeedsCrossfire || origMoboSupportsCf);
                    bool moboRequired = moboMustChange || socketChanged || !origMoboSupportsGpu;
                    if (moboRequired && unlockedMobo == null)
                    {
                        continue; // Motherboard is locked/committed and cannot support this CPU socket or dual-GPU mode
                    }

                    SecondarySlot moboSlot = BuildMoboSlot(
                        unlockedMobo, moboKeep, moboBaseRole, moboRequired,
                        bundle, gpu.NeedsSli, gpu.NeedsCrossfire, activeBrands);
                    if (moboSlot != null && moboSlot.Options.Count == 0) continue;

                    int pairWatts = baseOtherWatts + cpu.Watts + gpu.Watts;
                    bool psuRequiredForPower = basePsuWatts < int.MaxValue && pairWatts > basePsuWatts;
                    if (psuRequiredForPower && unlockedPsu == null)
                    {
                        continue; // PSU is locked/committed and cannot power this CPU+GPU pair
                    }

                    SecondarySlot psuSlot = BuildPsuSlot(
                        unlockedPsu, psuKeep, psuBaseRole, psuMustChange || psuRequiredForPower,
                        psuRequiredForPower, pairWatts, basePsuWatts, paretoPsus, brandParetoPsus, activeBrands);
                    if (psuSlot != null && psuSlot.Options.Count == 0) continue;

                    // Assemble secondary slots for this (RAM, CPU, GPU) core
                    List<SecondarySlot> secSlots = new(6);
                    if (moboSlot != null) secSlots.Add(moboSlot);
                    if (coolerSlot != null) secSlots.Add(coolerSlot);
                    if (psuSlot != null) secSlots.Add(psuSlot);
                    if (storageSlot != null) secSlots.Add(storageSlot);
                    for (int e = 0; e < staticExtraSlots.Count; e++) secSlots.Add(staticExtraSlots[e]);

                    int coreCost = ram.Cost + cpu.Cost + gpu.Cost;
                    int coreKeep = ram.Keep + cpu.Keep + gpu.Keep;
                    int[] coreBrands = brandDim > 0 ? new int[brandDim] : null;
                    if (brandDim > 0)
                    {
                        AddBrandCounts(coreBrands, ram.BrandCounts);
                        AddBrandCounts(coreBrands, cpu.BrandCounts);
                        AddBrandCounts(coreBrands, gpu.BrandCounts);
                    }

                    // Precompute max possible remaining keep & min possible remaining cost for branch-and-bound pruning
                    int slotCount = secSlots.Count;
                    int[] suffixMaxKeep = new int[slotCount + 1];
                    int[] suffixMinCost = new int[slotCount + 1];
                    for (int i = slotCount - 1; i >= 0; i--)
                    {
                        int maxK = 0;
                        int minC = int.MaxValue;
                        foreach (SecondaryOption opt in secSlots[i].Options)
                        {
                            if (opt.Keep > maxK) maxK = opt.Keep;
                            if (opt.Cost < minC) minC = opt.Cost;
                        }
                        suffixMaxKeep[i] = suffixMaxKeep[i + 1] + maxK;
                        suffixMinCost[i] = suffixMinCost[i + 1] + (minC == int.MaxValue ? 0 : minC);
                    }

                    SecondaryOption[] currentChoices = new SecondaryOption[slotCount];
                    int[] currentBrands = brandDim > 0 ? (int[])coreBrands.Clone() : null;

                    SearchSecondarySlots(
                        0, coreCost, coreKeep, currentBrands, currentChoices,
                        secSlots, suffixMaxKeep, suffixMinCost,
                        requiredBrandCounts, strictCap, graceCap,
                        ram, cpu, gpu, combinedScore, pairWatts,
                        ref bestFeasible, ref bestFallback);
                }
            }
        }

        SolverSolution winner = bestFeasible ?? bestFallback;
        if (winner == null)
        {
            if (hasBenchTarget)
            {
                report.ProjectedBenchmarkScore = SafeGet3dMarkScore(basePc);
            }
            report.FailureReason = "No compatible swap plan meets all job objectives with currently unlocked shop parts.";
            return report;
        }

        report.ExceedsBudget = !winner.WithinGrace && hasBudget;
        if (hasBenchTarget)
        {
            report.ProjectedBenchmarkScore = winner.CombinedBenchScore;
        }

        // Materialize winning swaps into report.Rows and untouched unlocked parts into report.KeptParts
        List<string> brandLabels = activeBrands;

        // 1. GPU (unified across single & dual GPU configurations)
        static string FormatGpuGroupName(List<PartInstance> gpus)
        {
            if (gpus == null || gpus.Count == 0) return "GPU";
            if (gpus.Count == 1) return gpus[0].GetPart().m_uiName;
            string firstId = gpus[0].GetPart().m_id;
            if (gpus.All(g => g.GetPart().m_id == firstId))
            {
                return $"{gpus.Count}× {gpus[0].GetPart().m_uiName}";
            }
            return string.Join(" + ", gpus.Select(g => g.GetPart().m_uiName).ToArray());
        }

        if (winner.Gpu != null && !winner.Gpu.IsKeepOriginal)
        {
            if (winner.Gpu.IsFreeRemoveExtra)
            {
                if (winner.Gpu.KeptUnlockedGpu != null)
                {
                    PartDesc keptDesc = winner.Gpu.KeptUnlockedGpu.GetPart();
                    report.KeptParts.Add(new KeptInPcEntry
                    {
                        SlotLabel = "GPU #1",
                        OriginalPartName = keptDesc.m_uiName,
                        KeepValue = winner.Gpu.KeptUnlockedGpu.GetResaleValue(),
                        Reason = "kept (single GPU sufficient)"
                    });
                }

                List<PartInstance> removed = winner.Gpu.RemovedUnlockedGpus ?? new List<PartInstance>();
                if (removed.Count > 0)
                {
                    PartDesc firstRemoved = removed[0].GetPart();
                    string label = removed.Count == 1 ? "GPU #2" : $"Extra GPUs ({removed.Count}×)";
                    string note = winner.Gpu.Note;
                    if (hasBenchTarget) note = AppendNote(note, $"3DMark {winner.CombinedBenchScore}");
                    SwapRole role = ResolveRole(firstRemoved.m_type);
                    SwappablePartRow freeRow = MakeRow(label, firstRemoved.m_type, role, true,
                        FormatGpuGroupName(removed), removed.Count, winner.Gpu.Keep, null, 0, note);
                    freeRow.IsFreeRemoval = true;
                    report.Rows.Add(freeRow);
                }
            }
            else if (winner.Gpu.IsAddSecondToOriginal && winner.Gpu.Part != null)
            {
                string note = winner.Gpu.Note;
                if (hasBenchTarget) note = AppendNote(note, $"For 3DMark {winner.CombinedBenchScore}");
                note = AppendMatchedBrandNotes(note, winner.Gpu.Part, brandLabels);
                report.Rows.Add(MakeRow("GPU #2 (Add)", winner.Gpu.Part.m_type, SwapRole.TargetUnmet, false,
                    "(empty slot)", 0, 0, winner.Gpu.Part, 1, note));

                PartInstance keptInst = winner.Gpu.KeptUnlockedGpu ?? (unlockedGpus.Count > 0 ? unlockedGpus[0] : null);
                if (keptInst != null)
                {
                    PartDesc origGpu = keptInst.GetPart();
                    report.KeptParts.Add(new KeptInPcEntry
                    {
                        SlotLabel = "GPU #1",
                        OriginalPartName = origGpu.m_uiName,
                        KeepValue = keptInst.GetResaleValue(),
                        Reason = "paired for dual GPU"
                    });
                }
            }
            else if (winner.Gpu.IsSwapSecondMatching && winner.Gpu.Part != null)
            {
                if (winner.Gpu.KeptUnlockedGpu != null)
                {
                    PartDesc keptDesc = winner.Gpu.KeptUnlockedGpu.GetPart();
                    report.KeptParts.Add(new KeptInPcEntry
                    {
                        SlotLabel = "GPU #1",
                        OriginalPartName = keptDesc.m_uiName,
                        KeepValue = winner.Gpu.KeptUnlockedGpu.GetResaleValue(),
                        Reason = "paired for dual GPU"
                    });
                }

                List<PartInstance> removed = winner.Gpu.RemovedUnlockedGpus ?? new List<PartInstance>();
                if (removed.Count > 0)
                {
                    PartDesc firstRemoved = removed[0].GetPart();
                    string label = removed.Count == 1 ? "GPU #2" : $"GPU #2 ({removed.Count}× → 1×)";
                    string note = winner.Gpu.Note;
                    if (hasBenchTarget) note = AppendNote(note, $"For 3DMark {winner.CombinedBenchScore}");
                    note = AppendMatchedBrandNotes(note, winner.Gpu.Part, brandLabels);
                    SwapRole role = gpuMustChange || hasBenchTarget ? SwapRole.TargetUnmet : ResolveRole(firstRemoved.m_type);
                    report.Rows.Add(MakeRow(label, firstRemoved.m_type, role, false,
                        FormatGpuGroupName(removed), removed.Count, winner.Gpu.Keep, winner.Gpu.Part, 1, note));
                }
            }
            else if (winner.Gpu.Part != null && unlockedGpus.Count > 0)
            {
                List<PartInstance> removed = winner.Gpu.RemovedUnlockedGpus ?? unlockedGpus;
                PartDesc firstOrig = removed[0].GetPart();
                string label = winner.Gpu.IsDual
                    ? "GPU (Dual)"
                    : (removed.Count > 1 ? $"GPU ({removed.Count}× → 1×)" : "GPU");
                string note = winner.Gpu.Note;
                if (hasBenchTarget) note = AppendNote(note, $"For 3DMark {winner.CombinedBenchScore}");
                note = AppendMatchedBrandNotes(note, winner.Gpu.Part, brandLabels);
                SwapRole role = gpuMustChange || hasBenchTarget ? SwapRole.TargetUnmet : ResolveRole(firstOrig.m_type);
                report.Rows.Add(MakeRow(label, firstOrig.m_type, role, false,
                    FormatGpuGroupName(removed), removed.Count, winner.Gpu.Keep, winner.Gpu.Part, winner.Gpu.Qty, note));
            }
        }
        else if (unlockedGpus.Count > 0)
        {
            for (int gi = 0; gi < unlockedGpus.Count; gi++)
            {
                PartInstance gInst = unlockedGpus[gi];
                PartDesc origGpu = gInst.GetPart();
                string label = unlockedGpus.Count > 1 ? $"GPU #{gi + 1}" : "GPU";
                report.KeptParts.Add(new KeptInPcEntry
                {
                    SlotLabel = label,
                    OriginalPartName = origGpu.m_uiName,
                    KeepValue = gInst.GetResaleValue(),
                    Reason = hasBenchTarget ? "kept for 3DMark/budget" : "over budget"
                });
            }
        }

        // 2. CPU
        if (unlockedCpu != null)
        {
            PartDesc origCpu = unlockedCpu.GetPart();
            if (!winner.Cpu.IsKeepOriginal && winner.Cpu.Part != null)
            {
                string note = winner.Cpu.Note;
                if (hasBenchTarget) note = AppendNote(note, $"For 3DMark {winner.CombinedBenchScore}");
                note = AppendMatchedBrandNotes(note, winner.Cpu.Part, brandLabels);
                SwapRole role = cpuMustChange ? SwapRole.TargetUnmet : (hasBenchTarget ? SwapRole.TargetMet : ResolveRole(PartDesc.Type.CPU));
                report.Rows.Add(MakeRow("CPU", PartDesc.Type.CPU, role, false, origCpu.m_uiName, 1, unlockedCpu.GetResaleValue(), winner.Cpu.Part, 1, note));
            }
            else
            {
                report.KeptParts.Add(new KeptInPcEntry
                {
                    SlotLabel = "CPU",
                    OriginalPartName = origCpu.m_uiName,
                    KeepValue = unlockedCpu.GetResaleValue(),
                    Reason = hasBenchTarget ? "kept for 3DMark/budget" : "over budget"
                });
            }
        }

        // 3. RAM
        if (unlockedRam.Count > 0)
        {
            string origName = unlockedRam.Count > 1
                ? $"{unlockedRam.Count}× {unlockedRam[0].GetPart().m_uiName}"
                : unlockedRam[0].GetPart().m_uiName;
            if (!winner.Ram.IsKeepOriginal && winner.Ram.Part != null)
            {
                string note = winner.Ram.Note;
                if (hasBenchTarget) note = AppendNote(note, $"3DMark ≥{winner.CombinedBenchScore}");
                note = AppendMatchedBrandNotes(note, winner.Ram.Part, brandLabels);
                SwapRole role = ramRequiredUnmet ? SwapRole.TargetUnmet : ResolveRole(PartDesc.Type.RAM);
                report.Rows.Add(MakeRow("RAM", PartDesc.Type.RAM, role, false, origName, unlockedRam.Count, ramKeepTotal, winner.Ram.Part, winner.Ram.Qty, note));
            }
            else
            {
                report.KeptParts.Add(new KeptInPcEntry
                {
                    SlotLabel = "RAM",
                    OriginalPartName = origName,
                    KeepValue = ramKeepTotal,
                    Reason = hasBenchTarget ? "kept for 3DMark/budget" : "over budget"
                });
            }
        }

        // 4. Secondary slots (Mobo, Cooler, PSU, Storage, Extra GPUs, Other)
        for (int i = 0; i < winner.SecondarySlots.Count; i++)
        {
            SecondarySlot slot = winner.SecondarySlots[i];
            SecondaryOption choice = winner.SecondaryChoices[i];
            if (choice == null || choice.IsKeepOriginal)
            {
                report.KeptParts.Add(new KeptInPcEntry
                {
                    SlotLabel = slot.SlotLabel,
                    OriginalPartName = slot.OriginalPartName,
                    KeepValue = slot.KeepValue,
                    Reason = "over budget"
                });
                continue;
            }

            if (choice.IsFreeRemoval)
            {
                SwappablePartRow freeRow = MakeRow(slot.SlotLabel, slot.PartType, slot.BaseRole, true,
                    slot.OriginalPartName, slot.OriginalCount, slot.KeepValue, null, 0, choice.Note);
                freeRow.IsFreeRemoval = true;
                report.Rows.Add(freeRow);
            }
            else if (choice.Part != null)
            {
                string note = AppendMatchedBrandNotes(choice.Note, choice.Part, brandLabels);
                report.Rows.Add(MakeRow(slot.SlotLabel, slot.PartType, slot.BaseRole, false,
                    slot.OriginalPartName, slot.OriginalCount, slot.KeepValue, choice.Part, choice.Qty, note));
            }
        }

        // Sort: Target (Unmet) first, then Target (Met), then Collateral by best Keep Value per dollar
        report.Rows = report.Rows
            .OrderBy(r => r.Role == SwapRole.TargetUnmet ? 0 : (r.Role == SwapRole.TargetMet ? 1 : 2))
            .ThenByDescending(r => r.SwapCost > 0 ? (float)r.KeepValue / r.SwapCost : (r.KeepValue > 0 ? float.MaxValue : 0f))
            .ThenByDescending(r => r.KeepValue)
            .ToList();

        report.TotalKeepValue = report.Rows.Sum(r => r.KeepValue);
        report.TotalCollateralKeepValue = report.Rows.Where(r => r.IsCollateral).Sum(r => r.KeepValue);
        report.TotalRecommendedSwapCost = report.Rows.Sum(r => r.SwapCost);

        return report;
    }

    private static void SearchSecondarySlots(
        int idx,
        int cost,
        int keep,
        int[] brandCounts,
        SecondaryOption[] choices,
        List<SecondarySlot> slots,
        int[] suffixMaxKeep,
        int[] suffixMinCost,
        int[] requiredBrands,
        int strictCap,
        int graceCap,
        RamCand ram,
        CpuCand cpu,
        GpuCand gpu,
        int combinedScore,
        int peakWatts,
        ref SolverSolution bestFeasible,
        ref SolverSolution bestFallback)
    {
        int n = slots.Count;
        if (idx == n)
        {
            if (requiredBrands.Length > 0)
            {
                for (int b = 0; b < requiredBrands.Length; b++)
                {
                    if (brandCounts[b] < requiredBrands[b]) return;
                }
            }

            bool withinGrace = cost <= graceCap;
            bool withinStrict = cost <= strictCap;

            if (withinGrace)
            {
                if (IsBetterFeasible(keep, withinStrict, cost, bestFeasible))
                {
                    bestFeasible = new SolverSolution
                    {
                        WithinGrace = true,
                        WithinStrict = withinStrict,
                        TotalKeep = keep,
                        TotalCost = cost,
                        CombinedBenchScore = combinedScore,
                        PeakWatts = peakWatts,
                        Ram = ram,
                        Cpu = cpu,
                        Gpu = gpu,
                        SecondarySlots = slots,
                        SecondaryChoices = (SecondaryOption[])choices.Clone()
                    };
                }
            }
            else if (bestFeasible == null)
            {
                if (bestFallback == null || cost < bestFallback.TotalCost || (cost == bestFallback.TotalCost && keep > bestFallback.TotalKeep))
                {
                    bestFallback = new SolverSolution
                    {
                        WithinGrace = false,
                        WithinStrict = false,
                        TotalKeep = keep,
                        TotalCost = cost,
                        CombinedBenchScore = combinedScore,
                        PeakWatts = peakWatts,
                        Ram = ram,
                        Cpu = cpu,
                        Gpu = gpu,
                        SecondarySlots = slots,
                        SecondaryChoices = (SecondaryOption[])choices.Clone()
                    };
                }
            }
            return;
        }

        // Branch-and-bound pruning when we already have a feasible solution
        if (bestFeasible != null)
        {
            if (cost + suffixMinCost[idx] > graceCap) return;
            if (keep + suffixMaxKeep[idx] < bestFeasible.TotalKeep) return;
        }

        List<SecondaryOption> opts = slots[idx].Options;
        for (int i = 0; i < opts.Count; i++)
        {
            SecondaryOption opt = opts[i];
            int nextCost = cost + opt.Cost;
            if (bestFeasible != null && nextCost + suffixMinCost[idx + 1] > graceCap) continue;

            choices[idx] = opt;
            if (brandCounts != null && opt.BrandCounts != null)
            {
                AddBrandCounts(brandCounts, opt.BrandCounts);
            }

            SearchSecondarySlots(
                idx + 1, nextCost, keep + opt.Keep, brandCounts, choices,
                slots, suffixMaxKeep, suffixMinCost,
                requiredBrands, strictCap, graceCap,
                ram, cpu, gpu, combinedScore, peakWatts,
                ref bestFeasible, ref bestFallback);

            if (brandCounts != null && opt.BrandCounts != null)
            {
                SubtractBrandCounts(brandCounts, opt.BrandCounts);
            }
        }
    }

    private static bool IsBetterFeasible(int keep, bool withinStrict, int cost, SolverSolution current)
    {
        if (current == null) return true;
        if (keep != current.TotalKeep) return keep > current.TotalKeep;
        if (withinStrict != current.WithinStrict) return withinStrict;
        return cost < current.TotalCost;
    }

    private static Dictionary<CpuSocket, SocketBundle> BuildSocketBundles(
        CpuSocket origSocket,
        PartInstance unlockedMobo,
        PartInstance unlockedCooler,
        ComputerSave basePc,
        List<PartDesc> shopParts,
        RAMType? lockedRamType,
        int lockedRamCount,
        int lockedM2Count,
        int lockedGpuCount,
        bool requiresAioCooler,
        bool allowDualGpu,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        List<string> activeBrands)
    {
        Dictionary<CpuSocket, SocketBundle> bundles = new();
        HashSet<CpuSocket> candidateSockets = new() { origSocket };

        if (unlockedMobo != null)
        {
            foreach (PartDesc p in shopParts)
            {
                if (p is PartDescCPU cpu)
                {
                    candidateSockets.Add(cpu.m_socket);
                }
            }
        }

        PartDesc origMobo = basePc.motherboardID?.GetPart();
        PartDesc origCooler = basePc.cpuCoolerID?.GetPart();
        int brandDim = activeBrands.Count;

        foreach (CpuSocket sock in candidateSockets)
        {
            SocketBundle bundle = new() { Socket = sock };

            // Find cheapest compatible Motherboard for this socket (and per required brand), plus CrossFire & SLI variants when dual GPU is considered
            if (unlockedMobo != null && origMobo != null)
            {
                bundle.CheapestMobo = FindMoboForSocket(origMobo, sock, basePc, shopParts, lockedRamType, lockedRamCount, lockedM2Count, lockedGpuCount, upgrades, installs, null);
                for (int b = 0; b < brandDim; b++)
                {
                    PartDesc bm = FindMoboForSocket(origMobo, sock, basePc, shopParts, lockedRamType, lockedRamCount, lockedM2Count, lockedGpuCount, upgrades, installs, activeBrands[b]);
                    if (bm != null && bm != bundle.CheapestMobo)
                    {
                        bundle.BrandMobos[b] = bm;
                    }
                }

                if (allowDualGpu)
                {
                    bundle.CheapestCfMobo = FindMoboForSocket(origMobo, sock, basePc, shopParts, lockedRamType, lockedRamCount, lockedM2Count, lockedGpuCount, upgrades, installs, null, requireSli: false, requireCrossfire: true);
                    bundle.CheapestSliMobo = FindMoboForSocket(origMobo, sock, basePc, shopParts, lockedRamType, lockedRamCount, lockedM2Count, lockedGpuCount, upgrades, installs, null, requireSli: true, requireCrossfire: false);
                    for (int b = 0; b < brandDim; b++)
                    {
                        PartDesc bcf = FindMoboForSocket(origMobo, sock, basePc, shopParts, lockedRamType, lockedRamCount, lockedM2Count, lockedGpuCount, upgrades, installs, activeBrands[b], requireSli: false, requireCrossfire: true);
                        if (bcf != null && bcf != bundle.CheapestCfMobo)
                        {
                            bundle.BrandCfMobos[b] = bcf;
                        }
                        PartDesc bsli = FindMoboForSocket(origMobo, sock, basePc, shopParts, lockedRamType, lockedRamCount, lockedM2Count, lockedGpuCount, upgrades, installs, activeBrands[b], requireSli: true, requireCrossfire: false);
                        if (bsli != null && bsli != bundle.CheapestSliMobo)
                        {
                            bundle.BrandSliMobos[b] = bsli;
                        }
                    }
                }
            }

            // Skip cross-socket if no compatible shop motherboard exists for it
            if (sock != origSocket && bundle.CheapestMobo == null)
            {
                continue;
            }

            // Build a lightweight ComputerSave with a representative motherboard for cooler compatibility checks
            ComputerSave sockPc = SafeClone(basePc);
            if (sock != origSocket && bundle.CheapestMobo != null)
            {
                sockPc.motherboardID = new PartInstance(bundle.CheapestMobo.m_id);
                PartDesc sampleCpu = shopParts.FirstOrDefault(p => p is PartDescCPU c && c.m_socket == sock);
                if (sampleCpu != null) sockPc.cpuID = new PartInstance(sampleCpu.m_id);
            }

            bundle.OrigCoolerFits = sock == origSocket || (origCooler != null && IsCompatible(origCooler, sockPc));

            if (unlockedCooler != null && origCooler != null)
            {
                bundle.CheapestCooler = FindCoolerForPc(origCooler, sockPc, shopParts, requiresAioCooler, upgrades, installs, null);
                for (int b = 0; b < brandDim; b++)
                {
                    PartDesc bc = FindCoolerForPc(origCooler, sockPc, shopParts, requiresAioCooler, upgrades, installs, activeBrands[b]);
                    if (bc != null && bc != bundle.CheapestCooler)
                    {
                        bundle.BrandCoolers[b] = bc;
                    }
                }
            }

            // Skip cross-socket if original cooler doesn't fit AND we can't buy a compatible shop cooler
            if (!bundle.OrigCoolerFits && bundle.CheapestCooler == null)
            {
                continue;
            }

            bundles[sock] = bundle;
        }

        return bundles;
    }

    private static List<RamCand> BuildRamCandidates(
        List<PartInstance> unlockedRam,
        bool ramRequiredUnmet,
        int ramKeepTotal,
        ComputerSave basePc,
        List<PartDesc> shopParts,
        int? ramTargetGb,
        bool hasBenchTarget,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        List<string> activeBrands)
    {
        List<RamCand> cands = new();
        int brandDim = activeBrands.Count;

        if (unlockedRam.Count == 0)
        {
            cands.Add(new RamCand { IsKeepOriginal = true, Cost = 0, Keep = 0 });
            return cands;
        }

        if (!ramRequiredUnmet)
        {
            cands.Add(new RamCand { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        HashSet<string> seen = new();
        void TryAddRam(PartDesc part, int qty, string note)
        {
            if (part == null || qty <= 0) return;
            string key = $"{part.m_id}:{qty}";
            if (!seen.Add(key)) return;
            cands.Add(new RamCand
            {
                IsKeepOriginal = false,
                Part = part,
                Qty = qty,
                Cost = part.m_price * qty,
                Keep = ramKeepTotal,
                Note = note,
                BrandCounts = ComputeBrandCounts(part, qty, activeBrands)
            });
        }

        FindRecommendedRam(basePc, shopParts, ramTargetGb, upgrades, installs, out PartDesc cheapestRam, out int cheapestQty, out string cheapestNote);
        TryAddRam(cheapestRam, cheapestQty, cheapestNote);

        // Add cheapest valid RAM per required brand
        for (int b = 0; b < brandDim; b++)
        {
            string brand = activeBrands[b];
            FindRecommendedRam(basePc, shopParts, ramTargetGb, upgrades, installs, out PartDesc bRam, out int bQty, out string bNote,
                (r, _) => IsBrandMatch(r, brand));
            TryAddRam(bRam, bQty, bNote);
        }

        // For 3DMark jobs, also add up to 2 faster Pareto RAM options (higher MHz or dual-channel) in case faster RAM helps hit 3DMark
        if (hasBenchTarget && cheapestRam is PartDescRAM baseRamDesc)
        {
            int addedFaster = 0;
            int minSpeed = baseRamDesc.m_speedMhz;
            foreach (PartDesc p in shopParts)
            {
                if (addedFaster >= 2) break;
                if (p is not PartDescRAM r || r.m_speedMhz <= minSpeed) continue;
                FindRecommendedRam(basePc, new List<PartDesc> { r }, ramTargetGb, upgrades, installs, out PartDesc fastRam, out int fastQty, out string fastNote);
                if (fastRam != null)
                {
                    TryAddRam(fastRam, fastQty, fastNote);
                    minSpeed = r.m_speedMhz;
                    addedFaster++;
                }
            }
        }

        if (cands.Count == 0)
        {
            cands.Add(new RamCand { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        return cands;
    }

    private static List<CpuCand> BuildCpuCandidates(
        PartInstance unlockedCpu,
        bool cpuMustChange,
        CpuSocket origSocket,
        Dictionary<CpuSocket, SocketBundle> socketBundles,
        ComputerSave ramPc,
        List<PartDesc> shopParts,
        bool hasBenchTarget,
        ProgramRequirementsDesc canPlayReq,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        List<string> activeBrands)
    {
        List<CpuCand> cands = new();
        int origCpuScore = hasBenchTarget ? SafeGet3dMarkCpuScore(ramPc) : 0;
        int origCpuWatts = (ramPc.cpuID?.GetPart() as PartDescCPU)?.m_wattage ?? 0;

        if (unlockedCpu == null)
        {
            cands.Add(new CpuCand { IsKeepOriginal = true, Socket = origSocket, Score = origCpuScore, Cost = 0, Keep = 0, Watts = origCpuWatts });
            return cands;
        }

        if (!cpuMustChange)
        {
            cands.Add(new CpuCand { IsKeepOriginal = true, Socket = origSocket, Score = origCpuScore, Cost = 0, Keep = 0, Watts = origCpuWatts });
        }

        int cpuKeep = unlockedCpu.GetResaleValue();
        float origCpuQuality = unlockedCpu.GetPart()?.GetQuality() ?? 0f;
        bool cpuUpg = upgrades.ContainsKey(PartDesc.Type.CPU);
        PartDesc installCpuRef = installs.TryGetValue(PartDesc.Type.CPU, out KeyValuePair<PartDesc, int> instCpu) ? instCpu.Key : null;
        float? minInstallCpuQual = installCpuRef != null ? installCpuRef.GetQuality() : null;
        float? minCpuPlayScore = canPlayReq?.m_cpu != null ? canPlayReq.m_cpu.Test() : null;
        string cpuNote = cpuUpg
            ? "Min upgrade"
            : (installCpuRef != null ? $"≥ {installCpuRef.m_uiName}" : null);
        int brandDim = activeBrands.Count;

        // Per-socket Pareto frontier (strictly increasing score with price for 3DMark, or cheapest valid CPU otherwise)
        Dictionary<CpuSocket, int> bestScoreBySocket = new();
        Dictionary<CpuSocket, int[]> brandBestScoreBySocket = new();
        HashSet<string> addedIds = new();

        foreach (PartDesc p in shopParts)
        {
            if (p.m_type != PartDesc.Type.CPU || p is not PartDescCPU cpuDesc) continue;
            if (!socketBundles.TryGetValue(cpuDesc.m_socket, out SocketBundle bundle)) continue;
            if (cpuUpg && p.GetQuality() <= origCpuQuality) continue;
            if (minInstallCpuQual.HasValue && p.GetQuality() < minInstallCpuQual.Value) continue;
            if (minCpuPlayScore.HasValue && cpuDesc.Test() < minCpuPlayScore.Value) continue;
            if (cpuDesc.m_socket == origSocket && !IsCompatible(p, ramPc)) continue;

            if (!bestScoreBySocket.TryGetValue(cpuDesc.m_socket, out int bestSc))
            {
                bestSc = -1;
            }
            if (brandDim > 0 && !brandBestScoreBySocket.TryGetValue(cpuDesc.m_socket, out int[] bBestSc))
            {
                bBestSc = new int[brandDim];
                for (int b = 0; b < brandDim; b++) bBestSc[b] = -1;
                brandBestScoreBySocket[cpuDesc.m_socket] = bBestSc;
            }

            int sc = 0;
            if (hasBenchTarget)
            {
                // Fresh clone per CPU so a throwing/stale BiosConfig.Update on one socket can never poison m_biosUpdating for later CPUs
                ComputerSave sim = SafeClone(ramPc);
                sim.cpuID = new PartInstance(p.m_id);
                if (cpuDesc.m_socket != origSocket && bundle.CheapestMobo != null)
                {
                    sim.motherboardID = new PartInstance(bundle.CheapestMobo.m_id);
                    if (!bundle.OrigCoolerFits && bundle.CheapestCooler != null)
                    {
                        sim.cpuCoolerID = new PartInstance(bundle.CheapestCooler.m_id);
                    }
                }
                sc = SafeGet3dMarkCpuScore(sim);
            }

            bool take = hasBenchTarget ? (sc > bestSc) : (bestSc < 0);
            if (take)
            {
                bestScoreBySocket[cpuDesc.m_socket] = hasBenchTarget ? sc : 1;
            }

            bool brandTake = false;
            if (brandDim > 0)
            {
                int[] bArr = brandBestScoreBySocket[cpuDesc.m_socket];
                for (int b = 0; b < brandDim; b++)
                {
                    if (!IsBrandMatch(p, activeBrands[b])) continue;
                    bool bt = hasBenchTarget ? (sc > bArr[b]) : (bArr[b] < 0);
                    if (bt)
                    {
                        bArr[b] = hasBenchTarget ? sc : 1;
                        brandTake = true;
                    }
                }
            }

            if ((take || brandTake) && addedIds.Add(p.m_id))
            {
                cands.Add(new CpuCand
                {
                    IsKeepOriginal = false,
                    Part = p,
                    Socket = cpuDesc.m_socket,
                    Score = sc,
                    Cost = p.m_price,
                    Keep = cpuKeep,
                    Watts = cpuDesc.m_wattage,
                    Note = cpuNote,
                    BrandCounts = ComputeBrandCounts(p, 1, activeBrands)
                });
            }
        }

        if (cands.Count == 0)
        {
            cands.Add(new CpuCand { IsKeepOriginal = true, Socket = origSocket, Score = origCpuScore, Cost = 0, Keep = 0, Watts = origCpuWatts });
        }

        return cands;
    }

    private static List<GpuCand> BuildGpuCandidates(
        List<PartInstance> unlockedGpus,
        bool gpuMustChange,
        bool requiresDoubleGpu,
        int committedGpuCount,
        int lockedGpuCount,
        ComputerSave basePc,
        List<PartDesc> shopParts,
        bool hasBenchTarget,
        ProgramRequirementsDesc canPlayReq,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        List<string> activeBrands)
    {
        List<GpuCand> cands = new();
        List<PartDescGPU> existingGpus = basePc?.pciSlots != null
            ? basePc.pciSlots.Where(p => p != null).Select(p => p.GetPart() as PartDescGPU).Where(g => g != null).ToList()
            : new List<PartDescGPU>();

        List<PartDescGPU> fixedGpuDescs = new();
        if (basePc?.pciSlots != null)
        {
            int seenCommitted = 0;
            for (int s = 0; s < basePc.pciSlots.Length; s++)
            {
                PartInstance pi = basePc.pciSlots[s];
                if (pi == null) continue;
                if (pi.GetJobId() != 0)
                {
                    if (pi.GetPart() is PartDescGPU g) fixedGpuDescs.Add(g);
                }
                else if (seenCommitted < committedGpuCount)
                {
                    if (pi.GetPart() is PartDescGPU g) fixedGpuDescs.Add(g);
                    seenCommitted++;
                }
            }
        }
        int fixedGpuCount = fixedGpuDescs.Count;
        int totalUnlockedGpuKeep = unlockedGpus.Sum(p => p.GetResaleValue());

        PartDesc installGpuRef = null;
        int installGpuQty = 1;
        if (installs.TryGetValue(PartDesc.Type.GPU, out KeyValuePair<PartDesc, int> instG))
        {
            installGpuRef = instG.Key;
            installGpuQty = Mathf.Max(1, instG.Value);
        }
        else if (installs.TryGetValue(PartDesc.Type.WATER_COOLED_GPU, out KeyValuePair<PartDesc, int> instWc))
        {
            installGpuRef = instWc.Key;
            installGpuQty = Mathf.Max(1, instWc.Value);
        }
        float? minInstallGpuQual = installGpuRef != null ? installGpuRef.GetQuality() : null;

        bool alreadyHasDualGpu = existingGpus.Count >= 2;
        bool needDualGpu = (requiresDoubleGpu && !alreadyHasDualGpu) ||
                           (installGpuRef != null && installGpuQty >= 2 && existingGpus.Count(g => g.GetQuality() >= minInstallGpuQual.Value) < installGpuQty);
        bool allowDualGpu = requiresDoubleGpu || hasBenchTarget || alreadyHasDualGpu || (installGpuRef != null && installGpuQty >= 2);

        int origGpuScore = hasBenchTarget ? SafeGet3dMarkGpuScore(basePc) : 0;
        int origGpuWatts = existingGpus.Sum(g => g.m_wattage);

        if (unlockedGpus.Count == 0 && !needDualGpu)
        {
            cands.Add(new GpuCand
            {
                IsKeepOriginal = true,
                IsDual = alreadyHasDualGpu,
                NeedsSli = alreadyHasDualGpu && existingGpus[0].m_useSLI,
                NeedsCrossfire = alreadyHasDualGpu && !existingGpus[0].m_useSLI,
                Score = origGpuScore,
                Cost = 0,
                Keep = 0,
                Watts = origGpuWatts
            });
            return cands;
        }

        if (!gpuMustChange && !needDualGpu)
        {
            cands.Add(new GpuCand
            {
                IsKeepOriginal = true,
                IsDual = alreadyHasDualGpu,
                NeedsSli = alreadyHasDualGpu && existingGpus[0].m_useSLI,
                NeedsCrossfire = alreadyHasDualGpu && !existingGpus[0].m_useSLI,
                Score = origGpuScore,
                Cost = 0,
                Keep = 0,
                Watts = origGpuWatts
            });
        }

        PartDesc origGpu = unlockedGpus.FirstOrDefault()?.GetPart() ?? existingGpus.FirstOrDefault();
        float origGpuQuality = existingGpus.Count > 0 ? existingGpus.Max(g => g.GetQuality()) : (origGpu?.GetQuality() ?? 0f);
        bool gpuUpg = upgrades.ContainsKey(PartDesc.Type.GPU) || upgrades.ContainsKey(PartDesc.Type.WATER_COOLED_GPU);
        float? minGpuPlayScore = canPlayReq?.m_gpu != null ? canPlayReq.m_gpu.Test() : null;
        int? minVramGb = canPlayReq?.m_gpu != null ? canPlayReq.m_gpu.m_vramGb : null;
        string gpuNote = gpuUpg
            ? "Min upgrade"
            : (installGpuRef != null ? $"≥ {installGpuRef.m_uiName}" : null);
        int brandDim = activeBrands.Count;

        // 0. Free removal of extra unlocked GPU(s) when PC starts with 2+ GPUs and a single remaining GPU is sufficient
        if (!needDualGpu && !requiresDoubleGpu && !gpuMustChange && unlockedGpus.Count > 0 && existingGpus.Count >= 2 && fixedGpuCount <= 1)
        {
            if (fixedGpuCount == 1)
            {
                PartDescGPU remainGpu = fixedGpuDescs[0];
                bool ok = (!minInstallGpuQual.HasValue || (installGpuQty <= 1 && remainGpu.GetQuality() >= minInstallGpuQual.Value)) &&
                          (!minGpuPlayScore.HasValue || remainGpu.Test() >= minGpuPlayScore.Value) &&
                          (!minVramGb.HasValue || remainGpu.m_vramGb >= minVramGb.Value);
                if (ok)
                {
                    int sc = hasBenchTarget ? RigDesignerSolver.CalculateGpuScore(remainGpu, 1) : 0;
                    cands.Add(new GpuCand
                    {
                        IsKeepOriginal = false,
                        IsDual = false,
                        IsFreeRemoveExtra = true,
                        Score = sc,
                        Cost = 0,
                        Keep = totalUnlockedGpuKeep,
                        Watts = remainGpu.m_wattage,
                        Note = "Free pull ($0 — single GPU sufficient)",
                        RemovedUnlockedGpus = new List<PartInstance>(unlockedGpus)
                    });
                }
            }
            else if (unlockedGpus.Count >= 2)
            {
                // Try keeping each distinct unlocked GPU model (picking lowest-resale instance to keep in PC)
                HashSet<string> triedKeepIds = new(StringComparer.OrdinalIgnoreCase);
                foreach (PartInstance candidateKeep in unlockedGpus.OrderBy(p => p.GetResaleValue()))
                {
                    if (candidateKeep.GetPart() is not PartDescGPU remainGpu) continue;
                    if (!triedKeepIds.Add(remainGpu.m_id)) continue;

                    bool ok = (!minInstallGpuQual.HasValue || (installGpuQty <= 1 && remainGpu.GetQuality() >= minInstallGpuQual.Value)) &&
                              (!minGpuPlayScore.HasValue || remainGpu.Test() >= minGpuPlayScore.Value) &&
                              (!minVramGb.HasValue || remainGpu.m_vramGb >= minVramGb.Value);
                    if (!ok) continue;

                    List<PartInstance> removed = unlockedGpus.Where(p => p != candidateKeep).ToList();
                    int sc = hasBenchTarget ? RigDesignerSolver.CalculateGpuScore(remainGpu, 1) : 0;
                    cands.Add(new GpuCand
                    {
                        IsKeepOriginal = false,
                        IsDual = false,
                        IsFreeRemoveExtra = true,
                        Score = sc,
                        Cost = 0,
                        Keep = removed.Sum(p => p.GetResaleValue()),
                        Watts = remainGpu.m_wattage,
                        Note = "Free pull ($0 — single GPU sufficient)",
                        KeptUnlockedGpu = candidateKeep,
                        RemovedUnlockedGpus = removed
                    });
                }
            }
        }

        ComputerSave gpuSim = SafeClone(basePc);
        if (gpuSim.pciSlots != null)
        {
            for (int s = 0; s < gpuSim.pciSlots.Length; s++)
            {
                if (gpuSim.pciSlots[s] != null && gpuSim.pciSlots[s].GetJobId() == 0)
                {
                    gpuSim.pciSlots[s] = null;
                }
            }
        }

        bool preferWc = origGpu != null && origGpu.m_type == PartDesc.Type.WATER_COOLED_GPU;

        // 1. Single-GPU replacement (replaces ALL unlocked GPUs with 1x shop GPU; only when no fixed GPU remains and dual GPU is not mandatory)
        if (!needDualGpu && fixedGpuCount == 0 && unlockedGpus.Count > 0)
        {
            int bestScore = -1;
            int[] brandBestScore = new int[brandDim];
            for (int b = 0; b < brandDim; b++) brandBestScore[b] = -1;
            HashSet<string> addedSingleIds = new();

            foreach (PartDesc g in shopParts)
            {
                bool match = preferWc
                    ? g.m_type == PartDesc.Type.WATER_COOLED_GPU
                    : (g.m_type == PartDesc.Type.GPU || g.m_type == PartDesc.Type.WATER_COOLED_GPU);
                if (!match || g is not PartDescGPU gpuDesc) continue;
                if (gpuUpg && g.GetQuality() <= origGpuQuality) continue;
                if (minInstallGpuQual.HasValue && g.GetQuality() < minInstallGpuQual.Value) continue;
                if (minGpuPlayScore.HasValue && gpuDesc.Test() < minGpuPlayScore.Value) continue;
                if (minVramGb.HasValue && gpuDesc.m_vramGb < minVramGb.Value) continue;
                if (!IsCompatible(g, gpuSim)) continue;

                int sc = hasBenchTarget ? RigDesignerSolver.CalculateGpuScore(gpuDesc, 1) : 0;

                bool take = hasBenchTarget ? (sc > bestScore) : (bestScore < 0);
                if (take) bestScore = hasBenchTarget ? sc : 1;

                bool brandTake = false;
                for (int b = 0; b < brandDim; b++)
                {
                    if (!IsBrandMatch(g, activeBrands[b])) continue;
                    bool bt = hasBenchTarget ? (sc > brandBestScore[b]) : (brandBestScore[b] < 0);
                    if (bt)
                    {
                        brandBestScore[b] = hasBenchTarget ? sc : 1;
                        brandTake = true;
                    }
                }

                if ((take || brandTake) && addedSingleIds.Add(g.m_id))
                {
                    cands.Add(new GpuCand
                    {
                        IsKeepOriginal = false,
                        IsDual = false,
                        Part = g,
                        Qty = 1,
                        Score = sc,
                        Cost = g.m_price,
                        Keep = totalUnlockedGpuKeep,
                        Watts = gpuDesc.m_wattage,
                        Note = gpuNote,
                        BrandCounts = ComputeBrandCounts(g, 1, activeBrands),
                        RemovedUnlockedGpus = new List<PartInstance>(unlockedGpus)
                    });
                }
            }
        }

        // 2. Dual-GPU options:
        //    (a) Keep 1 existing GPU + pair with 1x matching shop GPU (either add to single GPU, or swap GPU #2 on a dual-GPU PC)
        //    (b) Replace ALL unlocked GPUs with 2x identical dual-capable shop GPUs
        if (allowDualGpu)
        {
            // (a) Keep 1 existing GPU + 1x matching shop GPU (same chipset, VRAM, SLI/CF mode, m_doubleGPU)
            PartDescGPU pairBaseGpu = null;
            PartInstance pairKeptInst = null;
            List<PartInstance> pairRemoved = null;
            bool isAddSecond = false;
            bool isSwapSecond = false;

            if (existingGpus.Count == 1)
            {
                pairBaseGpu = existingGpus[0];
                pairKeptInst = unlockedGpus.Count > 0 ? unlockedGpus[0] : null;
                pairRemoved = new List<PartInstance>();
                isAddSecond = true;
            }
            else if (existingGpus.Count >= 2 && unlockedGpus.Count >= 1 && fixedGpuCount <= 1)
            {
                if (fixedGpuCount == 1)
                {
                    pairBaseGpu = fixedGpuDescs[0];
                    pairKeptInst = null;
                    pairRemoved = new List<PartInstance>(unlockedGpus);
                }
                else
                {
                    pairKeptInst = unlockedGpus.OrderBy(p => p.GetResaleValue()).First();
                    pairBaseGpu = pairKeptInst.GetPart() as PartDescGPU;
                    pairRemoved = unlockedGpus.Where(p => p != pairKeptInst).ToList();
                }
                isSwapSecond = true;
            }

            if (pairBaseGpu != null && pairBaseGpu.m_doubleGPU && !string.IsNullOrEmpty(pairBaseGpu.m_chipSet) &&
                (!minInstallGpuQual.HasValue || installGpuQty < 2 || pairBaseGpu.GetQuality() >= minInstallGpuQual.Value))
            {
                int pairKeep = pairRemoved.Sum(p => p.GetResaleValue());
                int bestPairScore = -1;
                int[] brandBestPairScore = new int[brandDim];
                for (int b = 0; b < brandDim; b++) brandBestPairScore[b] = -1;
                HashSet<string> addedPairIds = new();

                foreach (PartDesc g in shopParts)
                {
                    if (g is not PartDescGPU gpuDesc || !gpuDesc.m_doubleGPU) continue;
                    if (gpuDesc.m_useSLI != pairBaseGpu.m_useSLI) continue;
                    if (!string.Equals(gpuDesc.m_chipSet, pairBaseGpu.m_chipSet, StringComparison.OrdinalIgnoreCase)) continue;
                    if (gpuDesc.m_vramGb != pairBaseGpu.m_vramGb) continue;
                    if (gpuUpg && g.GetQuality() <= origGpuQuality) continue;
                    if (minInstallGpuQual.HasValue && g.GetQuality() < minInstallGpuQual.Value) continue;
                    if (minGpuPlayScore.HasValue && gpuDesc.Test() < minGpuPlayScore.Value) continue;
                    if (minVramGb.HasValue && gpuDesc.m_vramGb < minVramGb.Value) continue;
                    if (!IsGpuCaseCompatible(gpuDesc, basePc)) continue;

                    int sc = hasBenchTarget
                        ? Math.Min(RigDesignerSolver.CalculateGpuScore(pairBaseGpu, 2), RigDesignerSolver.CalculateGpuScore(gpuDesc, 2))
                        : 0;

                    bool take = hasBenchTarget ? (sc > bestPairScore) : (bestPairScore < 0);
                    if (take) bestPairScore = hasBenchTarget ? sc : 1;

                    bool brandTake = false;
                    for (int b = 0; b < brandDim; b++)
                    {
                        if (!IsBrandMatch(g, activeBrands[b])) continue;
                        bool bt = hasBenchTarget ? (sc > brandBestPairScore[b]) : (brandBestPairScore[b] < 0);
                        if (bt)
                        {
                            brandBestPairScore[b] = hasBenchTarget ? sc : 1;
                            brandTake = true;
                        }
                    }

                    if ((take || brandTake) && addedPairIds.Add(g.m_id))
                    {
                        string modeLabel = gpuDesc.m_useSLI ? "SLI" : "CrossFire";
                        cands.Add(new GpuCand
                        {
                            IsKeepOriginal = false,
                            IsDual = true,
                            IsAddSecondToOriginal = isAddSecond,
                            IsSwapSecondMatching = isSwapSecond,
                            NeedsSli = gpuDesc.m_useSLI,
                            NeedsCrossfire = !gpuDesc.m_useSLI,
                            Part = g,
                            Qty = 1,
                            Score = sc,
                            Cost = g.m_price,
                            Keep = pairKeep,
                            Watts = pairBaseGpu.m_wattage + gpuDesc.m_wattage,
                            Note = AppendNote(gpuNote, $"Dual GPU ({modeLabel})"),
                            BrandCounts = ComputeBrandCounts(g, 1, activeBrands),
                            KeptUnlockedGpu = pairKeptInst,
                            RemovedUnlockedGpus = pairRemoved
                        });
                    }
                }
            }

            // (b) Replace ALL unlocked GPUs with 2x identical dual-capable shop GPU (Pareto-pruned per SLI / CrossFire & per brand)
            if (unlockedGpus.Count > 0 && fixedGpuCount == 0)
            {
                int bestCfScore = -1;
                int bestSliScore = -1;
                int[] brandBestCfScore = new int[brandDim];
                int[] brandBestSliScore = new int[brandDim];
                for (int b = 0; b < brandDim; b++)
                {
                    brandBestCfScore[b] = -1;
                    brandBestSliScore[b] = -1;
                }
                HashSet<string> addedDualIds = new();

                foreach (PartDesc g in shopParts)
                {
                    bool match = preferWc
                        ? g.m_type == PartDesc.Type.WATER_COOLED_GPU
                        : (g.m_type == PartDesc.Type.GPU || g.m_type == PartDesc.Type.WATER_COOLED_GPU);
                    if (!match || g is not PartDescGPU gpuDesc || !gpuDesc.m_doubleGPU) continue;
                    if (gpuUpg && g.GetQuality() <= origGpuQuality) continue;
                    if (minInstallGpuQual.HasValue && g.GetQuality() < minInstallGpuQual.Value) continue;
                    if (minGpuPlayScore.HasValue && gpuDesc.Test() < minGpuPlayScore.Value) continue;
                    if (minVramGb.HasValue && gpuDesc.m_vramGb < minVramGb.Value) continue;
                    if (!IsGpuCaseCompatible(gpuDesc, basePc)) continue;

                    int sc = hasBenchTarget ? RigDesignerSolver.CalculateGpuScore(gpuDesc, 2) : 0;

                    bool take;
                    if (gpuDesc.m_useSLI)
                    {
                        take = hasBenchTarget ? (sc > bestSliScore) : (bestSliScore < 0);
                        if (take) bestSliScore = hasBenchTarget ? sc : 1;
                    }
                    else
                    {
                        take = hasBenchTarget ? (sc > bestCfScore) : (bestCfScore < 0);
                        if (take) bestCfScore = hasBenchTarget ? sc : 1;
                    }

                    bool brandTake = false;
                    int[] brandBest = gpuDesc.m_useSLI ? brandBestSliScore : brandBestCfScore;
                    for (int b = 0; b < brandDim; b++)
                    {
                        if (!IsBrandMatch(g, activeBrands[b])) continue;
                        bool bt = hasBenchTarget ? (sc > brandBest[b]) : (brandBest[b] < 0);
                        if (bt)
                        {
                            brandBest[b] = hasBenchTarget ? sc : 1;
                            brandTake = true;
                        }
                    }

                    if ((take || brandTake) && addedDualIds.Add(g.m_id))
                    {
                        string modeLabel = gpuDesc.m_useSLI ? "SLI" : "CrossFire";
                        cands.Add(new GpuCand
                        {
                            IsKeepOriginal = false,
                            IsDual = true,
                            IsAddSecondToOriginal = false,
                            NeedsSli = gpuDesc.m_useSLI,
                            NeedsCrossfire = !gpuDesc.m_useSLI,
                            Part = g,
                            Qty = 2,
                            Score = sc,
                            Cost = g.m_price * 2,
                            Keep = totalUnlockedGpuKeep,
                            Watts = gpuDesc.m_wattage * 2,
                            Note = AppendNote(gpuNote, $"Dual GPU ({modeLabel})"),
                            BrandCounts = ComputeBrandCounts(g, 2, activeBrands),
                            RemovedUnlockedGpus = new List<PartInstance>(unlockedGpus)
                        });
                    }
                }
            }
        }

        if (cands.Count == 0 && !needDualGpu)
        {
            cands.Add(new GpuCand
            {
                IsKeepOriginal = true,
                IsDual = alreadyHasDualGpu,
                NeedsSli = alreadyHasDualGpu && existingGpus[0].m_useSLI,
                NeedsCrossfire = alreadyHasDualGpu && !existingGpus[0].m_useSLI,
                Score = origGpuScore,
                Cost = 0,
                Keep = 0,
                Watts = origGpuWatts
            });
        }

        return cands;
    }

    private static SecondarySlot BuildMoboSlot(
        PartInstance unlockedMobo, int moboKeep, SwapRole baseRole, bool mustChange,
        SocketBundle bundle, bool needsSli, bool needsCrossfire, List<string> activeBrands)
    {
        if (unlockedMobo == null) return null;

        SecondarySlot slot = new()
        {
            SlotLabel = "Motherboard",
            PartType = PartDesc.Type.MOTHERBOARD,
            BaseRole = mustChange ? SwapRole.TargetUnmet : baseRole,
            OriginalPartName = unlockedMobo.GetPart().m_uiName,
            OriginalCount = 1,
            KeepValue = moboKeep
        };

        if (!mustChange)
        {
            slot.Options.Add(new SecondaryOption { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        PartDesc cheapestMobo = needsSli
            ? bundle.CheapestSliMobo
            : (needsCrossfire ? bundle.CheapestCfMobo : bundle.CheapestMobo);
        Dictionary<int, PartDesc> brandMobos = needsSli
            ? bundle.BrandSliMobos
            : (needsCrossfire ? bundle.BrandCfMobos : bundle.BrandMobos);
        string moboNote = needsSli ? "SLI" : (needsCrossfire ? "CrossFire" : null);

        HashSet<string> seen = new();
        if (cheapestMobo != null && seen.Add(cheapestMobo.m_id))
        {
            slot.Options.Add(new SecondaryOption
            {
                Part = cheapestMobo,
                Qty = 1,
                Cost = cheapestMobo.m_price,
                Keep = moboKeep,
                Note = moboNote,
                BrandCounts = ComputeBrandCounts(cheapestMobo, 1, activeBrands)
            });
        }
        foreach (PartDesc bm in brandMobos.Values)
        {
            if (bm != null && seen.Add(bm.m_id))
            {
                slot.Options.Add(new SecondaryOption
                {
                    Part = bm,
                    Qty = 1,
                    Cost = bm.m_price,
                    Keep = moboKeep,
                    Note = moboNote,
                    BrandCounts = ComputeBrandCounts(bm, 1, activeBrands)
                });
            }
        }

        return slot;
    }

    private static SecondarySlot BuildCoolerSlot(
        PartInstance unlockedCooler, int coolerKeep, SwapRole baseRole, bool mustChange,
        SocketBundle bundle, List<string> activeBrands)
    {
        if (unlockedCooler == null) return null;

        PartDesc orig = unlockedCooler.GetPart();
        SecondarySlot slot = new()
        {
            SlotLabel = "CPU Cooler",
            PartType = orig.m_type,
            BaseRole = mustChange ? SwapRole.TargetUnmet : baseRole,
            OriginalPartName = orig.m_uiName,
            OriginalCount = 1,
            KeepValue = coolerKeep
        };

        if (!mustChange)
        {
            slot.Options.Add(new SecondaryOption { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        HashSet<string> seen = new();
        if (bundle.CheapestCooler != null && seen.Add(bundle.CheapestCooler.m_id))
        {
            slot.Options.Add(new SecondaryOption
            {
                Part = bundle.CheapestCooler,
                Qty = 1,
                Cost = bundle.CheapestCooler.m_price,
                Keep = coolerKeep,
                BrandCounts = ComputeBrandCounts(bundle.CheapestCooler, 1, activeBrands)
            });
        }
        foreach (PartDesc bc in bundle.BrandCoolers.Values)
        {
            if (bc != null && seen.Add(bc.m_id))
            {
                slot.Options.Add(new SecondaryOption
                {
                    Part = bc,
                    Qty = 1,
                    Cost = bc.m_price,
                    Keep = coolerKeep,
                    BrandCounts = ComputeBrandCounts(bc, 1, activeBrands)
                });
            }
        }

        return slot;
    }

    private static SecondarySlot BuildPsuSlot(
        PartInstance unlockedPsu, int psuKeep, SwapRole baseRole, bool mustChange, bool requiredForPower,
        int peakWatts, int origPsuWatts,
        List<PartDescPSU> paretoPsus, Dictionary<int, List<PartDescPSU>> brandParetoPsus,
        List<string> activeBrands)
    {
        if (unlockedPsu == null) return null;

        string note = requiredForPower
            ? $"Required for power (≥{peakWatts}W > {origPsuWatts}W)"
            : $"≥{peakWatts}W load";

        SecondarySlot slot = new()
        {
            SlotLabel = "PSU",
            PartType = PartDesc.Type.PSU,
            BaseRole = mustChange ? SwapRole.TargetUnmet : baseRole,
            OriginalPartName = unlockedPsu.GetPart().m_uiName,
            OriginalCount = 1,
            KeepValue = psuKeep
        };

        if (!mustChange)
        {
            slot.Options.Add(new SecondaryOption { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        HashSet<string> seen = new();
        PartDescPSU cheapest = FirstPsuWithWatts(paretoPsus, peakWatts);
        if (cheapest != null && seen.Add(cheapest.m_id))
        {
            slot.Options.Add(new SecondaryOption
            {
                Part = cheapest,
                Qty = 1,
                Cost = cheapest.m_price,
                Keep = psuKeep,
                Note = note,
                BrandCounts = ComputeBrandCounts(cheapest, 1, activeBrands)
            });
        }

        for (int b = 0; b < activeBrands.Count; b++)
        {
            if (brandParetoPsus.TryGetValue(b, out List<PartDescPSU> bList))
            {
                PartDescPSU bp = FirstPsuWithWatts(bList, peakWatts);
                if (bp != null && seen.Add(bp.m_id))
                {
                    slot.Options.Add(new SecondaryOption
                    {
                        Part = bp,
                        Qty = 1,
                        Cost = bp.m_price,
                        Keep = psuKeep,
                        Note = note,
                        BrandCounts = ComputeBrandCounts(bp, 1, activeBrands)
                    });
                }
            }
        }

        return slot;
    }

    private static PartDescPSU FirstPsuWithWatts(List<PartDescPSU> pareto, int minWatts)
    {
        for (int i = 0; i < pareto.Count; i++)
        {
            if (pareto[i].m_wattage >= minWatts) return pareto[i];
        }
        return null;
    }

    private static SecondarySlot BuildStorageSlot(
        List<PartInstance> unlockedStorage, bool mustChange, ComputerSave startPc, ComputerSave basePc,
        List<PartDesc> shopParts, int? storageTargetGb, int lockedStorageCount, int lockedStorageGb,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        List<string> activeBrands, Func<PartDesc.Type, SwapRole> resolveRole)
    {
        if (unlockedStorage.Count == 0) return null;

        SwapRole role = unlockedStorage.Any(p => resolveRole(p.GetPart().m_type) == SwapRole.TargetUnmet)
            ? SwapRole.TargetUnmet
            : (unlockedStorage.Any(p => resolveRole(p.GetPart().m_type) == SwapRole.TargetMet)
                ? SwapRole.TargetMet
                : SwapRole.Collateral);

        int totalKeep = unlockedStorage.Sum(p => p.GetResaleValue());
        string origName = unlockedStorage.Count == 1
            ? unlockedStorage[0].GetPart().m_uiName
            : string.Join(" + ", unlockedStorage.Select(p => p.GetPart().m_uiName).ToArray());
        string slotLabel = unlockedStorage.Count > 1
            ? $"Storage ({unlockedStorage.Count} drives)"
            : unlockedStorage[0].GetPart().m_type switch
            {
                PartDesc.Type.M2 => "M.2 SSD",
                PartDesc.Type.SSD => "SSD",
                _ => "HDD"
            };

        SecondarySlot slot = new()
        {
            SlotLabel = slotLabel,
            PartType = unlockedStorage[0].GetPart().m_type,
            BaseRole = mustChange ? SwapRole.TargetUnmet : role,
            OriginalPartName = origName,
            OriginalCount = unlockedStorage.Count,
            KeepValue = totalKeep
        };

        FindRecommendedStorageGroup(
            unlockedStorage, startPc, basePc, shopParts, storageTargetGb, lockedStorageCount, lockedStorageGb,
            upgrades, installs, out PartDesc recSto, out int recStoQty, out bool freePull, out string stoNote);

        if (freePull)
        {
            slot.Options.Add(new SecondaryOption
            {
                IsFreeRemoval = true,
                Cost = 0,
                Keep = totalKeep,
                Note = stoNote
            });
            // Also allow buying a brand drive if a brand objective is active
            for (int b = 0; b < activeBrands.Count; b++)
            {
                List<PartDesc> brandShop = shopParts.Where(p => IsBrandMatch(p, activeBrands[b])).ToList();
                FindRecommendedStorageGroup(
                    unlockedStorage, startPc, basePc, brandShop, storageTargetGb, 0, lockedStorageGb,
                    upgrades, installs, out PartDesc bSto, out int bQty, out _, out string bNote);
                if (bSto != null)
                {
                    slot.Options.Add(new SecondaryOption
                    {
                        Part = bSto,
                        Qty = Mathf.Max(1, bQty),
                        Cost = bSto.m_price * Mathf.Max(1, bQty),
                        Keep = totalKeep,
                        Note = bNote,
                        BrandCounts = ComputeBrandCounts(bSto, Mathf.Max(1, bQty), activeBrands)
                    });
                }
            }
            return slot;
        }

        if (!mustChange)
        {
            slot.Options.Add(new SecondaryOption { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        HashSet<string> seen = new();
        if (recSto != null && seen.Add($"{recSto.m_id}:{recStoQty}"))
        {
            slot.Options.Add(new SecondaryOption
            {
                Part = recSto,
                Qty = Mathf.Max(1, recStoQty),
                Cost = recSto.m_price * Mathf.Max(1, recStoQty),
                Keep = totalKeep,
                Note = stoNote,
                BrandCounts = ComputeBrandCounts(recSto, Mathf.Max(1, recStoQty), activeBrands)
            });
        }

        for (int b = 0; b < activeBrands.Count; b++)
        {
            List<PartDesc> brandShop = shopParts.Where(p => IsBrandMatch(p, activeBrands[b])).ToList();
            FindRecommendedStorageGroup(
                unlockedStorage, startPc, basePc, brandShop, storageTargetGb, lockedStorageCount, lockedStorageGb,
                upgrades, installs, out PartDesc bSto, out int bQty, out _, out string bNote);
            if (bSto != null && seen.Add($"{bSto.m_id}:{bQty}"))
            {
                slot.Options.Add(new SecondaryOption
                {
                    Part = bSto,
                    Qty = Mathf.Max(1, bQty),
                    Cost = bSto.m_price * Mathf.Max(1, bQty),
                    Keep = totalKeep,
                    Note = bNote,
                    BrandCounts = ComputeBrandCounts(bSto, Mathf.Max(1, bQty), activeBrands)
                });
            }
        }

        if (slot.Options.Count == 0)
        {
            slot.Options.Add(new SecondaryOption { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        return slot;
    }

    private static SecondarySlot BuildGenericOtherSlot(
        PartInstance extra, ComputerSave basePc, List<PartDesc> shopParts,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        List<string> activeBrands, Func<PartDesc.Type, SwapRole> resolveRole)
    {
        PartDesc orig = extra.GetPart();
        int keep = extra.GetResaleValue();
        bool mustChange = upgrades.ContainsKey(orig.m_type) || installs.ContainsKey(orig.m_type);

        SecondarySlot slot = new()
        {
            SlotLabel = orig.m_type.ToString(),
            PartType = orig.m_type,
            BaseRole = mustChange ? SwapRole.TargetUnmet : resolveRole(orig.m_type),
            OriginalPartName = orig.m_uiName,
            OriginalCount = 1,
            KeepValue = keep
        };

        if (!mustChange)
        {
            slot.Options.Add(new SecondaryOption { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        HashSet<string> seen = new();
        float? minInstallQual = installs.TryGetValue(orig.m_type, out KeyValuePair<PartDesc, int> inst)
            ? inst.Key.GetQuality()
            : null;
        PartDesc rec = shopParts.FirstOrDefault(p =>
            p.MatchForUpgrade(orig.m_type) &&
            (!upgrades.ContainsKey(orig.m_type) || p.GetQuality() > orig.GetQuality()) &&
            (!minInstallQual.HasValue || p.GetQuality() >= minInstallQual.Value) &&
            IsCompatible(p, basePc));
        if (rec != null && seen.Add(rec.m_id))
        {
            slot.Options.Add(new SecondaryOption
            {
                Part = rec,
                Qty = 1,
                Cost = rec.m_price,
                Keep = keep,
                BrandCounts = ComputeBrandCounts(rec, 1, activeBrands)
            });
        }

        for (int b = 0; b < activeBrands.Count; b++)
        {
            string brand = activeBrands[b];
            PartDesc bRec = shopParts.FirstOrDefault(p =>
                p.MatchForUpgrade(orig.m_type) &&
                IsBrandMatch(p, brand) &&
                (!upgrades.ContainsKey(orig.m_type) || p.GetQuality() > orig.GetQuality()) &&
                (!minInstallQual.HasValue || p.GetQuality() >= minInstallQual.Value) &&
                IsCompatible(p, basePc));
            if (bRec != null && seen.Add(bRec.m_id))
            {
                slot.Options.Add(new SecondaryOption
                {
                    Part = bRec,
                    Qty = 1,
                    Cost = bRec.m_price,
                    Keep = keep,
                    BrandCounts = ComputeBrandCounts(bRec, 1, activeBrands)
                });
            }
        }

        if (slot.Options.Count == 0)
        {
            slot.Options.Add(new SecondaryOption { IsKeepOriginal = true, Cost = 0, Keep = 0 });
        }

        return slot;
    }

    private static bool IsKeepableUnlockedPart(PartInstance p)
    {
        if (p == null || p.GetJobId() != 0 || p.IsBroken())
        {
            return false;
        }

        PartDesc pd = p.GetPart();
        if (pd == null || !pd.m_canSell)
        {
            return false;
        }

        return pd.m_type != PartDesc.Type.CASE &&
               pd.m_type != PartDesc.Type.CASE_PART &&
               pd.m_type != PartDesc.Type.CASE_FAN;
    }

    private static SwappablePartRow MakeRow(
        string slotLabel, PartDesc.Type partType, SwapRole role, bool optional,
        string origName, int origCount, int keepValue, PartDesc recPart, int recQty, string note)
    {
        int qty = recPart != null ? Mathf.Max(1, recQty) : 0;
        return new SwappablePartRow
        {
            SlotLabel = slotLabel,
            PartType = partType,
            Role = role,
            ReplacementOptional = optional,
            OriginalPartName = origName ?? "Unknown",
            OriginalCount = origCount,
            KeepValue = keepValue,
            RecommendedPart = recPart,
            RecommendedQuantity = qty,
            SwapCost = recPart != null ? recPart.m_price * qty : 0,
            Note = note
        };
    }

    private static PartDesc FindMoboForSocket(
        PartDesc origMobo, CpuSocket targetSocket, ComputerSave simPc, List<PartDesc> shopParts,
        RAMType? lockedRamType, int lockedRamCount, int lockedM2Count, int lockedGpuCount,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        string requiredBrand,
        bool requireSli = false,
        bool requireCrossfire = false)
    {
        int minGpus = (requireSli || requireCrossfire) ? Mathf.Max(2, lockedGpuCount) : lockedGpuCount;
        float? minInstallQual = installs.TryGetValue(PartDesc.Type.MOTHERBOARD, out KeyValuePair<PartDesc, int> inst)
            ? inst.Key.GetQuality()
            : null;

        bool mustUpgrade = upgrades.ContainsKey(PartDesc.Type.MOTHERBOARD);
        float origQuality = origMobo.GetQuality();

        foreach (PartDesc m in shopParts)
        {
            if (m.m_type != PartDesc.Type.MOTHERBOARD) continue;
            if (!string.IsNullOrEmpty(requiredBrand) && !IsBrandMatch(m, requiredBrand)) continue;
            if (mustUpgrade && m.GetQuality() <= origQuality) continue;
            if (minInstallQual.HasValue && m.GetQuality() < minInstallQual.Value) continue;
            if (requireSli && !GetMoboSupportsSli(m)) continue;
            if (requireCrossfire && !GetMoboSupportsCrossfire(m)) continue;
            if (!MoboMatchesSocketAndRam(m, targetSocket, lockedRamType)) continue;
            if (!MoboHasEnoughSlots(m, lockedRamCount, lockedM2Count, minGpus)) continue;
            if (!IsCompatible(m, simPc)) continue;
            return m;
        }

        return null;
    }

    private static PartDesc FindCoolerForPc(
        PartDesc origCooler, ComputerSave simPc, List<PartDesc> shopParts, bool requiresAio,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        string requiredBrand)
    {
        PartDesc installCooler = null;
        if (installs.TryGetValue(origCooler.m_type, out KeyValuePair<PartDesc, int> instSame))
        {
            installCooler = instSame.Key;
        }
        else if (installs.TryGetValue(PartDesc.Type.LIQUID_COOLER, out KeyValuePair<PartDesc, int> instLiq))
        {
            installCooler = instLiq.Key;
        }
        else if (installs.TryGetValue(PartDesc.Type.AIR_COOLER, out KeyValuePair<PartDesc, int> instAir))
        {
            installCooler = instAir.Key;
        }
        else if (installs.TryGetValue(PartDesc.Type.CPU_BLOCK, out KeyValuePair<PartDesc, int> instBlk))
        {
            installCooler = instBlk.Key;
        }

        bool mustUpgrade = upgrades.ContainsKey(origCooler.m_type);
        float origQuality = origCooler.GetQuality();

        foreach (PartDesc c in shopParts)
        {
            if (!string.IsNullOrEmpty(requiredBrand) && !IsBrandMatch(c, requiredBrand)) continue;
            if (installCooler != null)
            {
                if (!c.MatchForUpgrade(installCooler.m_type) || c.GetQuality() < installCooler.GetQuality()) continue;
            }
            if (requiresAio)
            {
                if (c.m_type != PartDesc.Type.LIQUID_COOLER) continue;
            }
            else if (origCooler.m_type == PartDesc.Type.CPU_BLOCK)
            {
                if (c.m_type != PartDesc.Type.CPU_BLOCK) continue;
            }
            else
            {
                if (c.m_type != PartDesc.Type.AIR_COOLER && c.m_type != PartDesc.Type.LIQUID_COOLER) continue;
            }

            if (mustUpgrade && c.GetQuality() <= origQuality) continue;
            if (!IsCompatible(c, simPc)) continue;
            if (!LiquidCoolerFitsCase(c, simPc)) continue;
            return c;
        }

        return null;
    }

    private static void FindRecommendedRam(
        ComputerSave simPc, List<PartDesc> shopParts, int? ramTargetGb,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        out PartDesc bestPart, out int bestQty, out string note,
        Func<PartDescRAM, int, bool> extraFilter = null)
    {
        bestPart = null;
        bestQty = 1;
        note = null;

        float? minInstallStickQual = null;
        int minInstallSticks = 0;
        if (installs.TryGetValue(PartDesc.Type.RAM, out KeyValuePair<PartDesc, int> inst))
        {
            minInstallStickQual = inst.Key.GetQuality();
            minInstallSticks = Mathf.Max(1, inst.Value);
        }

        RAMType? moboRamType = GetMoboRamType(simPc.motherboardID?.GetPart());
        int totalSlots = GetMoboRamSlotCount(simPc.motherboardID?.GetPart(), simPc.ramSlots?.Length ?? 1);
        int lockedCount = 0;
        int lockedGb = 0;
        int lockedQualifyingSticks = 0;
        if (simPc?.ramSlots != null)
        {
            foreach (PartInstance r in simPc.ramSlots)
            {
                if (r != null && r.GetJobId() != 0)
                {
                    lockedCount++;
                    if (r.GetPart() is PartDescRAM lockedDesc)
                    {
                        lockedGb += lockedDesc.m_sizeGb;
                        if (minInstallStickQual.HasValue && lockedDesc.GetQuality() >= minInstallStickQual.Value)
                        {
                            lockedQualifyingSticks++;
                        }
                    }
                }
            }
        }
        int maxSlots = Mathf.Max(1, totalSlots - lockedCount);
        int neededInstallSticks = minInstallSticks > 0 ? Mathf.Max(1, minInstallSticks - lockedQualifyingSticks) : 0;

        int minGb = 1;
        int minSpeedExclusive = -1;
        if (ramTargetGb.HasValue)
        {
            minGb = ramTargetGb.Value;
            note = $"Target ≥{minGb}GB";
        }
        else if (upgrades.TryGetValue(PartDesc.Type.RAM, out UpgradePartObjective ramUpg))
        {
            int refGb = UpgradeRefGbField?.GetValue(ramUpg) is int g ? g : SafeGetRamGb(simPc);
            int minRating = UpgradeMinRamRatingField?.GetValue(ramUpg) is int r ? r : simPc.GetMinRAMRating();
            minGb = refGb + 1;
            minSpeedExclusive = minRating;
            note = $">{refGb}GB & >{minRating}MHz";
        }
        int neededMinGb = Mathf.Max(1, minGb - lockedGb);

        int bestTotalCost = int.MaxValue;
        foreach (PartDesc p in shopParts)
        {
            if (p is not PartDescRAM ram) continue;
            if (moboRamType.HasValue && ram.m_ramType != moboRamType.Value) continue;
            if (minSpeedExclusive >= 0 && ram.m_speedMhz <= minSpeedExclusive) continue;
            if (minInstallStickQual.HasValue && ram.GetQuality() < minInstallStickQual.Value) continue;
            if (ram.m_sizeGb <= 0) continue;

            int neededSticks = Mathf.CeilToInt((float)neededMinGb / ram.m_sizeGb);
            if (neededSticks < 1) neededSticks = 1;
            if (neededInstallSticks > neededSticks) neededSticks = neededInstallSticks;
            if (neededSticks > maxSlots) continue;
            if (extraFilter != null && !extraFilter(ram, neededSticks)) continue;

            int totalCost = ram.m_price * neededSticks;
            if (totalCost < bestTotalCost)
            {
                bestTotalCost = totalCost;
                bestPart = ram;
                bestQty = neededSticks;
            }
        }
    }

    private static void FindRecommendedStorageGroup(
        List<PartInstance> unlockedStorage, ComputerSave startPc, ComputerSave simPc, List<PartDesc> shopParts,
        int? storageTargetGb, int lockedStorageCount, int lockedStorageGb,
        Dictionary<PartDesc.Type, UpgradePartObjective> upgrades,
        Dictionary<PartDesc.Type, KeyValuePair<PartDesc, int>> installs,
        out PartDesc bestPart, out int bestQty, out bool noReplacementNeeded, out string note)
    {
        bestPart = null;
        bestQty = 0;
        noReplacementNeeded = false;
        note = null;

        PartDesc.Type? requiredStorageType = null;
        float minInstallDriveQual = 0f;
        int neededInstallDrives = 0;
        foreach (PartDesc.Type st in PartDesc.s_storageTypes)
        {
            if (installs.TryGetValue(st, out KeyValuePair<PartDesc, int> inst))
            {
                requiredStorageType = st;
                minInstallDriveQual = inst.Key.GetQuality();
                int lockedQualifying = startPc.allStorageSlots.Count(s =>
                    s != null && s.GetJobId() != 0 && s.GetPart() != null &&
                    s.GetPart().MatchForUpgrade(st) && s.GetPart().GetQuality() >= minInstallDriveQual);
                neededInstallDrives = Mathf.Max(1, Mathf.Max(1, inst.Value) - lockedQualifying);
                break;
            }
        }

        int minTotalGb = 0;
        if (storageTargetGb.HasValue)
        {
            minTotalGb = storageTargetGb.Value;
        }

        foreach (PartDesc.Type st in PartDesc.s_storageTypes)
        {
            if (upgrades.TryGetValue(st, out UpgradePartObjective stoUpg))
            {
                int refGb = UpgradeRefGbField?.GetValue(stoUpg) is int g ? g : SafeGetStorageGb(simPc);
                minTotalGb = Mathf.Max(minTotalGb, refGb + 1);
            }
        }

        int neededNewGb = Mathf.Max(0, minTotalGb - lockedStorageGb);

        if (!requiredStorageType.HasValue && lockedStorageCount > 0 && neededNewGb == 0)
        {
            noReplacementNeeded = true;
            note = "Free pull ($0 — locked drive remains)";
            return;
        }

        ComputerSave stoSim = SafeClone(simPc);
        if (stoSim.storageSlots != null)
        {
            for (int i = 0; i < stoSim.storageSlots.Length; i++)
            {
                if (stoSim.storageSlots[i] != null && stoSim.storageSlots[i].GetJobId() == 0)
                {
                    stoSim.storageSlots[i] = null;
                }
            }
        }
        if (stoSim.m2Slots != null)
        {
            for (int i = 0; i < stoSim.m2Slots.Length; i++)
            {
                if (stoSim.m2Slots[i] != null && stoSim.m2Slots[i].GetJobId() == 0)
                {
                    stoSim.m2Slots[i] = null;
                }
            }
        }

        if (!requiredStorageType.HasValue && neededNewGb == 0)
        {
            note = "USB OS if boot drive";
            foreach (PartDesc s in shopParts)
            {
                if (!PartDesc.s_storageTypes.Contains(s.m_type)) continue;
                if (GetAvailableStorageSlots(s, startPc, simPc, unlockedStorage) < 1) continue;
                if (IsCompatible(s, stoSim))
                {
                    bestPart = s;
                    bestQty = 1;
                    return;
                }
            }
            return;
        }

        note = minTotalGb > 0 ? $"≥{minTotalGb}GB, USB OS" : "USB OS if boot drive";
        int bestTotalCost = int.MaxValue;
        int bestDriveCount = int.MaxValue;
        int bestTotalGb = 0;

        foreach (PartDesc s in shopParts)
        {
            if (!PartDesc.s_storageTypes.Contains(s.m_type)) continue;
            if (requiredStorageType.HasValue && (!s.MatchForUpgrade(requiredStorageType.Value) || s.GetQuality() < minInstallDriveQual)) continue;
            int sizeGb = GetStorageSizeGb(s);
            if (sizeGb <= 0) continue;
            if (!IsCompatible(s, stoSim)) continue;

            int maxSlots = GetAvailableStorageSlots(s, startPc, simPc, unlockedStorage);
            if (maxSlots < 1) continue;

            int neededQty = neededNewGb > 0 ? Mathf.Max(1, Mathf.CeilToInt((float)neededNewGb / sizeGb)) : 1;
            if (neededInstallDrives > neededQty) neededQty = neededInstallDrives;
            if (neededQty > maxSlots) continue;

            int totalCost = s.m_price * neededQty;
            int totalGb = sizeGb * neededQty;

            if (totalCost < bestTotalCost ||
                (totalCost == bestTotalCost && neededQty < bestDriveCount) ||
                (totalCost == bestTotalCost && neededQty == bestDriveCount && totalGb > bestTotalGb))
            {
                bestTotalCost = totalCost;
                bestDriveCount = neededQty;
                bestTotalGb = totalGb;
                bestPart = s;
                bestQty = neededQty;
            }
        }
    }

    private static int GetAvailableStorageSlots(PartDesc drive, ComputerSave startPc, ComputerSave simPc, List<PartInstance> unlockedStorage)
    {
        if (drive == null) return 0;

        try
        {
            if (drive.m_type == PartDesc.Type.M2)
            {
                int lockedM2 = startPc?.m2Slots?.Count(s => s != null && s.GetJobId() != 0) ?? 0;
                PartDesc mobo = simPc?.motherboardID?.GetPart();
                if (mobo != null)
                {
                    GameObject prefab = PartsDatabase.GetPrefab(mobo);
                    Motherboard mb = prefab != null ? prefab.GetComponent<Motherboard>() : null;
                    if (mb?.m2Slots != null && mb.m2Slots.Length > 0)
                    {
                        bool sameMobo = startPc?.motherboardID?.GetPart() == mobo;
                        int fitsCount = 0;
                        int typeMatchCount = 0;
                        for (int i = 0; i < mb.m2Slots.Length; i++)
                        {
                            if (sameMobo && startPc.m2Slots != null && i < startPc.m2Slots.Length &&
                                startPc.m2Slots[i] != null && startPc.m2Slots[i].GetJobId() != 0)
                            {
                                continue;
                            }
                            if (SlotFitsStorage(mb.m2Slots[i], drive)) fitsCount++;
                            if (SlotMatchesStorageType(mb.m2Slots[i], drive.m_type)) typeMatchCount++;
                        }
                        int count = fitsCount > 0 ? fitsCount : typeMatchCount;
                        return sameMobo ? count : Mathf.Max(0, count - lockedM2);
                    }
                }
                return Mathf.Max(0, (simPc?.m2Slots?.Length ?? 0) - lockedM2);
            }

            PartDesc caseDesc = simPc?.caseID?.GetPart();
            if (caseDesc != null)
            {
                GameObject prefab = PartsDatabase.GetPrefab(caseDesc);
                Case caseComp = prefab != null ? prefab.GetComponent<Case>() : null;
                if (caseComp?.storageSlots != null && caseComp.storageSlots.Length > 0)
                {
                    int fitsCount = 0;
                    int typeMatchCount = 0;
                    for (int i = 0; i < caseComp.storageSlots.Length; i++)
                    {
                        if (startPc?.storageSlots != null && i < startPc.storageSlots.Length &&
                            startPc.storageSlots[i] != null && startPc.storageSlots[i].GetJobId() != 0)
                        {
                            continue;
                        }
                        if (SlotFitsStorage(caseComp.storageSlots[i], drive)) fitsCount++;
                        if (SlotMatchesStorageType(caseComp.storageSlots[i], drive.m_type)) typeMatchCount++;
                    }
                    return fitsCount > 0 ? fitsCount : typeMatchCount;
                }
            }
        }
        catch { }

        int fallback = startPc?.storageSlots?.Count(s => s == null || s.GetJobId() == 0) ?? 0;
        int unlockedSameType = unlockedStorage?.Count(p => p.GetPart().m_type == drive.m_type) ?? 0;
        return Mathf.Max(fallback, unlockedSameType);
    }

    private static bool SlotFitsStorage(Slot slot, PartDesc drive)
    {
        if (slot == null || drive == null) return false;
        try { return slot.FitsSlot(drive); }
        catch { return SlotMatchesStorageType(slot, drive.m_type); }
    }

    private static bool SlotMatchesStorageType(Slot slot, PartDesc.Type driveType)
    {
        if (slot == null) return false;
        if (string.IsNullOrEmpty(slot.partType)) return true;
        try
        {
            if (Enum.IsDefined(typeof(PartDesc.Type), slot.partType))
            {
                PartDesc.Type slotType = (PartDesc.Type)Enum.Parse(typeof(PartDesc.Type), slot.partType);
                return PartDesc.MatchForSlot(slotType, driveType);
            }
        }
        catch { }
        return string.Equals(slot.partType, driveType.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static PartDesc.Type GetUpgradePartType(UpgradePartObjective obj)
    {
        if (UpgradePartTypeField?.GetValue(obj) is PartDesc.Type pt)
        {
            return pt;
        }
        return PartDesc.Type.COUNT;
    }

    private static bool IsGpuCaseCompatible(PartDescGPU gpu, ComputerSave simPc)
    {
        if (gpu == null) return false;
        try
        {
            PartDesc casePart = simPc?.caseID?.GetPart();
            if (casePart != null && CaseDescType != null && CaseMaxGpuLengthField != null && CaseDescType.IsInstanceOfType(casePart))
            {
                if (CaseMaxGpuLengthField.GetValue(casePart) is int maxLen && maxLen != 0 && gpu.m_length > maxLen)
                {
                    return false;
                }
            }
            return true;
        }
        catch
        {
            return true;
        }
    }

    private static bool LiquidCoolerFitsCase(PartDesc cooler, ComputerSave simPc)
    {
        if (cooler == null || cooler.m_type != PartDesc.Type.LIQUID_COOLER) return true;
        PartDesc caseDesc = simPc?.caseID?.GetPart();
        return RigDesignerSolver.IsCoolerCompatibleWithCase(cooler, caseDesc);
    }

    private static bool GetMoboSupportsSli(PartDesc mobo)
    {
        if (mobo == null || MoboDescType == null || MoboSliField == null) return false;
        try
        {
            return MoboDescType.IsInstanceOfType(mobo) && MoboSliField.GetValue(mobo) is bool b && b;
        }
        catch { return false; }
    }

    private static bool GetMoboSupportsCrossfire(PartDesc mobo)
    {
        if (mobo == null || MoboDescType == null || MoboCfField == null) return false;
        try
        {
            return MoboDescType.IsInstanceOfType(mobo) && MoboCfField.GetValue(mobo) is bool b && b;
        }
        catch { return false; }
    }

    private static int GetMoboGpuSlotCount(PartDesc mobo, int fallback)
    {
        if (mobo != null)
        {
            try
            {
                GameObject prefab = PartsDatabase.GetPrefab(mobo);
                Motherboard mb = prefab != null ? prefab.GetComponent<Motherboard>() : null;
                if (mb?.gpuSlots != null && mb.gpuSlots.Length > 0)
                {
                    return mb.gpuSlots.Length;
                }
            }
            catch { }
        }
        return Mathf.Max(1, fallback);
    }

    private static bool IsCompatible(PartDesc part, ComputerSave simPc)
    {
        try
        {
            string reason = null;
            return part.GetCompatiblity(simPc, ref reason) == Compatibility.COMPATIBLE;
        }
        catch
        {
            return true;
        }
    }

    private static RAMType? GetMoboRamType(PartDesc mobo)
    {
        if (mobo == null || MoboRamTypeField == null) return null;
        try
        {
            if (MoboDescType.IsInstanceOfType(mobo) && MoboRamTypeField.GetValue(mobo) is RAMType rt)
            {
                return rt;
            }
        }
        catch { }
        return null;
    }

    private static RAMType? GetExistingRamType(ComputerSave pc, bool onlyLocked)
    {
        if (pc?.ramSlots == null) return null;
        foreach (PartInstance r in pc.ramSlots)
        {
            if (r == null) continue;
            if (onlyLocked && r.GetJobId() == 0) continue;
            if (r.GetPart() is PartDescRAM ramDesc)
            {
                return ramDesc.m_ramType;
            }
        }
        return null;
    }

    private static bool MoboMatchesSocketAndRam(PartDesc mobo, CpuSocket cpuSocket, RAMType? requiredRamType)
    {
        if (mobo == null || MoboDescType == null || !MoboDescType.IsInstanceOfType(mobo)) return false;
        try
        {
            if (MoboSocketField?.GetValue(mobo) is CpuSocket moboSocket)
            {
                string reason = null;
                if (!cpuSocket.IsCompatible(moboSocket, mobo.m_uiName, ref reason))
                {
                    return false;
                }
            }
            if (requiredRamType.HasValue && MoboRamTypeField?.GetValue(mobo) is RAMType moboRamType)
            {
                if (moboRamType != requiredRamType.Value)
                {
                    return false;
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool MoboHasEnoughSlots(PartDesc mobo, int minRam, int minM2, int minGpu)
    {
        if (minRam <= 0 && minM2 <= 0 && minGpu <= 0) return true;
        try
        {
            GameObject prefab = PartsDatabase.GetPrefab(mobo);
            Motherboard mb = prefab != null ? prefab.GetComponent<Motherboard>() : null;
            if (mb == null) return true;
            if (mb.ramSlots != null && mb.ramSlots.Length < minRam) return false;
            if (mb.m2Slots != null && mb.m2Slots.Length < minM2) return false;
            if (mb.gpuSlots != null && mb.gpuSlots.Length < minGpu) return false;
            return true;
        }
        catch
        {
            return true;
        }
    }

    private static int GetStorageSizeGb(PartDesc part)
    {
        if (part == null || StorageDescType == null || StorageSizeGbField == null) return 0;
        try
        {
            if (StorageDescType.IsInstanceOfType(part) && StorageSizeGbField.GetValue(part) is int gb)
            {
                return gb;
            }
        }
        catch { }
        return (int)part.GetQuality();
    }

    private static int GetMoboRamSlotCount(PartDesc mobo, int fallback)
    {
        if (mobo != null)
        {
            try
            {
                GameObject prefab = PartsDatabase.GetPrefab(mobo);
                Motherboard mb = prefab != null ? prefab.GetComponent<Motherboard>() : null;
                if (mb?.ramSlots != null && mb.ramSlots.Length > 0)
                {
                    return mb.ramSlots.Length;
                }
            }
            catch { }
        }
        return Mathf.Max(1, fallback);
    }

    private static int SafeGetRamGb(ComputerSave pc)
    {
        if (pc == null) return 0;
        try { return pc.GetRAM(); } catch { return 0; }
    }

    private static int SafeGetStorageGb(ComputerSave pc)
    {
        if (pc == null) return 0;
        try { return pc.GetStorage(); } catch { return 0; }
    }

    private static void ApplyRamToSimPc(ComputerSave pc, PartDesc ramPart, int qty)
    {
        if (pc?.ramSlots == null || ramPart == null) return;
        int placed = 0;
        for (int i = 0; i < pc.ramSlots.Length; i++)
        {
            if (pc.ramSlots[i] != null && pc.ramSlots[i].GetJobId() != 0)
            {
                continue;
            }
            if (placed < qty)
            {
                pc.ramSlots[i] = new PartInstance(ramPart.m_id);
                placed++;
            }
            else
            {
                pc.ramSlots[i] = null;
            }
        }
    }

    private static int SafeGetPeakConsumption(ComputerSave simPc)
    {
        try { return Mathf.Max(1, simPc.GetPeakConsumption()); }
        catch { return 300; }
    }

    private static ComputerSave SafeClone(ComputerSave pc)
    {
        if (pc == null) return null;
        ComputerSave clone = pc.Clone();
        if (pc.m_biosConfig != null)
        {
            clone.SetBiosConfig(pc.m_biosConfig.Clone());
        }
        return clone;
    }

    private static int SafeGet3dMarkScore(ComputerSave pc)
    {
        try { return pc.Get3dMarkScore(); } catch { return 0; }
    }

    private static int SafeGet3dMarkCpuScore(ComputerSave pc)
    {
        try { return pc.Get3dMarkCPUScore(); } catch { return 0; }
    }

    private static int SafeGet3dMarkGpuScore(ComputerSave pc)
    {
        try { return pc.Get3dMarkGPUScore(); } catch { return 0; }
    }

    private static bool IsBrandMatch(PartDesc part, string brand)
    {
        return part != null && !string.IsNullOrEmpty(brand) &&
               string.Equals(part.m_manufacturer, brand, StringComparison.OrdinalIgnoreCase);
    }

    private static int[] ComputeBrandCounts(PartDesc part, int qty, List<string> activeBrands)
    {
        if (activeBrands == null || activeBrands.Count == 0 || part == null || qty <= 0) return null;
        int[] counts = null;
        for (int b = 0; b < activeBrands.Count; b++)
        {
            if (IsBrandMatch(part, activeBrands[b]))
            {
                counts ??= new int[activeBrands.Count];
                counts[b] = qty;
            }
        }
        return counts;
    }

    private static void AddBrandCounts(int[] target, int[] delta)
    {
        if (target == null || delta == null) return;
        for (int i = 0; i < target.Length; i++) target[i] += delta[i];
    }

    private static void SubtractBrandCounts(int[] target, int[] delta)
    {
        if (target == null || delta == null) return;
        for (int i = 0; i < target.Length; i++) target[i] -= delta[i];
    }

    private static string AppendMatchedBrandNotes(string note, PartDesc part, List<string> activeBrands)
    {
        if (part == null || activeBrands == null) return note;
        for (int i = 0; i < activeBrands.Count; i++)
        {
            if (IsBrandMatch(part, activeBrands[i]))
            {
                note = AppendNote(note, $"Brand: {activeBrands[i]}");
            }
        }
        return note;
    }

    private static string AppendNote(string existing, string extra)
    {
        if (string.IsNullOrEmpty(extra)) return existing;
        if (string.IsNullOrEmpty(existing)) return extra;
        if (existing.IndexOf(extra, StringComparison.OrdinalIgnoreCase) >= 0) return existing;
        return $"{existing}, {extra}";
    }
}
