using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace PCBSJS;

public enum RigSolverMode
{
    MinCost,
    MaxBudget,
    MaxPCBayProfit
}

public enum RigSlotKind
{
    Case,
    Motherboard,
    Cpu,
    Gpu,
    Ram,
    Cooler,
    Psu,
    Storage
}

public enum OwnedPartsFilter
{
    PreferUsed,
    NewOnly
}

public sealed class RigDesignRequest
{
    public RigSolverMode Mode = RigSolverMode.MinCost;
    public int Target3DMark = 3000;
    public int MaxBudget = 0; // 0 = unlimited
    public OwnedPartsFilter OwnedFilter = OwnedPartsFilter.PreferUsed;
    public bool UseOwnedUsedParts
    {
        get => OwnedFilter == OwnedPartsFilter.PreferUsed;
        set => OwnedFilter = value ? OwnedPartsFilter.PreferUsed : OwnedPartsFilter.NewOnly;
    }
    public bool AllowDualGpu = true;
    public int? LinkedJobId;
    public int? SessionId;
    public string LinkedJobLabel;
    public Dictionary<string, int> SoftReservedOwnedParts;
    public string RequiredBrand;
    public int RequiredBrandCount = 0;
    public bool RequireAllNewParts = false;
    public string RequiredProgramLabel;
    public int MinRamGb = 0;
    public int MinRamSticks = 0;
    public int MinRamStickGb = 0;
    public int MinStorageGb = 0;
    public int MinVramGb = 0;
    public float MinCpuTest = 0f;
    public float MinGpuTest1 = 0f;
    public float MinMoboQuality = 0f;
    public float MinCaseQuality = 0f;
    public int MinPsuWattage = 0;
    public PartDesc.Type? RequiredStorageType = null;
    public PartDesc.Type? RequiredCoolerType = null;
    public float MinCoolerQuality = 0f;
    public bool RequireDualGpu = false;
    public Dictionary<RigSlotKind, RigPartChoice> PinnedSlots = new();

    private static readonly FieldInfo BrandMfrField =
        typeof(UseBrandObjective).GetField("m_manufacturer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo BrandCountField =
        typeof(UseBrandObjective).GetField("m_numberOfParts", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo InstallPartIdField =
        typeof(InstallPartObjective).GetField("m_partId", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo InstallPartCountField =
        typeof(InstallPartObjective).GetField("m_numberToInstall", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo RamTargetField =
        typeof(RamObjective).GetField("m_target", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo StorageTargetField =
        typeof(StorageObjective).GetField("m_target", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    public static RigDesignRequest FromJob(Job job)
    {
        RigDesignRequest req = new RigDesignRequest();
        if (job == null)
        {
            return req;
        }

        req.LinkedJobId = job.GetId();
        req.LinkedJobLabel = $"Job #{job.GetId()}";
        req.OwnedFilter = OwnedPartsFilter.NewOnly;

        int budget = job.GetBudget();
        req.MaxBudget = budget > 0 ? budget : 0;

        int targetScore = 0;
        bool hasExplicitSpecReq = false;
        List<Objective> objectives = job.GetObjectives();
        if (objectives != null)
        {
            foreach (Objective obj in objectives)
            {
                if (obj is BenchmarkScoreObjective benchObj)
                {
                    targetScore = Math.Max(targetScore, benchObj.GetTargetScore());
                }
                else if (obj is UseBrandObjective brandObj)
                {
                    string mfr = BrandMfrField?.GetValue(brandObj) as string;
                    int count = BrandCountField != null ? (int)BrandCountField.GetValue(brandObj) : 1;
                    if (!string.IsNullOrEmpty(mfr))
                    {
                        req.RequiredBrand = mfr;
                        req.RequiredBrandCount = Math.Max(1, count);
                    }
                }
                else if (obj is AllNewPartsObjective)
                {
                    req.RequireAllNewParts = true;
                    req.OwnedFilter = OwnedPartsFilter.NewOnly;
                }
                else if (obj is InstallPartObjective installObj)
                {
                    string partId = InstallPartIdField?.GetValue(installObj) as string;
                    int count = InstallPartCountField != null ? Math.Max(1, (int)InstallPartCountField.GetValue(installObj)) : 1;
                    PartDesc desc = !string.IsNullOrEmpty(partId) ? PartsDatabase.GetDesc(partId) : null;
                    if (desc != null)
                    {
                        hasExplicitSpecReq = true;
                        float quality = desc.GetQuality();
                        switch (desc.m_type)
                        {
                            case PartDesc.Type.CPU:
                                req.MinCpuTest = Math.Max(req.MinCpuTest, quality);
                                break;
                            case PartDesc.Type.GPU:
                            case PartDesc.Type.WATER_COOLED_GPU:
                                req.MinGpuTest1 = Math.Max(req.MinGpuTest1, quality);
                                if (count >= 2)
                                {
                                    req.RequireDualGpu = true;
                                    req.AllowDualGpu = true;
                                }
                                break;
                            case PartDesc.Type.RAM:
                                int stickGb = Mathf.CeilToInt(quality);
                                req.MinRamStickGb = Math.Max(req.MinRamStickGb, stickGb);
                                req.MinRamSticks = Math.Max(req.MinRamSticks, count);
                                req.MinRamGb = Math.Max(req.MinRamGb, stickGb * count);
                                break;
                            case PartDesc.Type.HDD:
                            case PartDesc.Type.SSD:
                            case PartDesc.Type.M2:
                                req.RequiredStorageType = desc.m_type;
                                req.MinStorageGb = Math.Max(req.MinStorageGb, Mathf.CeilToInt(quality));
                                break;
                            case PartDesc.Type.PSU:
                                req.MinPsuWattage = Math.Max(req.MinPsuWattage, Mathf.CeilToInt(quality));
                                break;
                            case PartDesc.Type.MOTHERBOARD:
                                req.MinMoboQuality = Math.Max(req.MinMoboQuality, quality);
                                break;
                            case PartDesc.Type.CASE:
                                req.MinCaseQuality = Math.Max(req.MinCaseQuality, quality);
                                break;
                            case PartDesc.Type.AIR_COOLER:
                            case PartDesc.Type.LIQUID_COOLER:
                                req.RequiredCoolerType = desc.m_type;
                                req.MinCoolerQuality = Math.Max(req.MinCoolerQuality, quality);
                                break;
                        }
                    }
                }
                else if (obj is RamObjective ramObj)
                {
                    int targetGb = RamTargetField != null ? (int)RamTargetField.GetValue(ramObj) : 0;
                    if (targetGb > 0)
                    {
                        req.MinRamGb = Math.Max(req.MinRamGb, targetGb);
                        hasExplicitSpecReq = true;
                    }
                }
                else if (obj is StorageObjective storageObj)
                {
                    int targetGb = StorageTargetField != null ? (int)StorageTargetField.GetValue(storageObj) : 0;
                    if (targetGb > 0)
                    {
                        req.MinStorageGb = Math.Max(req.MinStorageGb, targetGb);
                        hasExplicitSpecReq = true;
                    }
                }
                else if (obj is DoubleGPUObjective)
                {
                    req.RequireDualGpu = true;
                    req.AllowDualGpu = true;
                    hasExplicitSpecReq = true;
                }
                else if (obj is AIOWaterCooledObjective)
                {
                    req.RequiredCoolerType = PartDesc.Type.LIQUID_COOLER;
                    hasExplicitSpecReq = true;
                }
                else if (obj is CanPlayObjective playObj)
                {
                    string progKey = playObj.GetSoftware();
                    ProgramRequirementsDesc progReq = !string.IsNullOrEmpty(progKey)
                        ? CareerDesc.GetProgramRequirements(progKey)
                        : null;
                    if (progReq != null)
                    {
                        req.MinRamGb = Math.Max(req.MinRamGb, progReq.m_ram);
                        req.MinStorageGb = Math.Max(req.MinStorageGb, progReq.m_storage);
                        if (progReq.m_gpu != null)
                        {
                            req.MinVramGb = Math.Max(req.MinVramGb, progReq.m_gpu.m_vramGb);
                            req.MinGpuTest1 = Math.Max(req.MinGpuTest1, progReq.m_gpu.Test());
                        }
                        if (progReq.m_cpu != null)
                        {
                            req.MinCpuTest = Math.Max(req.MinCpuTest, progReq.m_cpu.Test());
                        }
                        string specType = progReq.m_type switch
                        {
                            ProgramRequirementsDesc.Type.min => "Min",
                            ProgramRequirementsDesc.Type.rec => "Rec",
                            ProgramRequirementsDesc.Type.x4k => "4K",
                            _ => progReq.m_type.ToString()
                        };
                        req.RequiredProgramLabel = $"{progReq.m_uiName} ({specType})";
                    }
                }
            }
        }

        req.Target3DMark = targetScore > 0 ? targetScore : 0;

        if (req.Target3DMark > 0 || !string.IsNullOrEmpty(req.RequiredProgramLabel) || hasExplicitSpecReq)
        {
            req.Mode = RigSolverMode.MinCost;
        }
        else if (req.MaxBudget > 0)
        {
            req.Mode = RigSolverMode.MaxBudget;
        }
        else
        {
            req.Mode = RigSolverMode.MinCost;
        }

        return req;
    }
}

public sealed class RigPartChoice
{
    public RigSlotKind Slot;
    public PartDesc Part;
    public bool IsOwned;
    public bool IsUsed;
    public int Quantity = 1;
    public int OutOfPocketCost => IsOwned ? 0 : (Part != null ? Part.m_price * Quantity : 0);
    public int BudgetValue
    {
        get
        {
            if (Part == null) return 0;
            if (!IsOwned || !IsUsed) return Part.m_price * Quantity;
            int pct = CareerConstants.s_invoiceUsedValue > 0 ? CareerConstants.s_invoiceUsedValue : 50;
            return (Part.m_sellPrice * pct / 100) * Quantity;
        }
    }
    public int SellValue => Part != null ? Part.m_sellPrice * Quantity : 0;
}

public sealed class StuffedPartRecommendation
{
    public PartDesc Part;
    public int Quantity;
    public int LooseSaleEstimate;
    public int InsidePcEstimate;
    public int ExtraProfit => InsidePcEstimate - LooseSaleEstimate;
}

public sealed class PickerFacet
{
    public string Key;
    public string Label;
    public List<string> Values = new();
    public Func<PartDesc, string, bool> Matcher;
}

public sealed class PickerCandidate
{
    public RigPartChoice Choice;
    public bool IsCompatible;
    public string StatSummary;
}

public sealed class RigDesignResult
{
    public bool Success;
    public string StatusMessage;
    public string WarningMessage;

    public RigPartChoice Case;
    public RigPartChoice Motherboard;
    public RigPartChoice Cpu;
    public RigPartChoice Gpu;
    public RigPartChoice Gpu2;
    public RigPartChoice Ram;
    public RigPartChoice Cooler;
    public RigPartChoice Psu;
    public RigPartChoice Storage;

    public bool IsDualGpu => (Gpu != null && Gpu.Quantity >= 2) || Gpu2 != null;
    public string MultiGpuLabel
    {
        get
        {
            if (!IsDualGpu || Gpu?.Part is not PartDescGPU g) return "";
            return g.m_useSLI ? "SLI" : "CrossFire";
        }
    }

    public List<StuffedPartRecommendation> StuffedParts = new();

    public int CpuScore;
    public int GpuScore;
    public int Total3DMark;
    public int EstimatedWattage;
    public int PsuWattage;

    public int OutOfPocketCost;
    public int InvoiceBudgetCost;
    public int OwnedPartCount;
    public int NewPartCount;
    public int ExcludedOwnedByOtherBuilds;

    // PCBay forecast
    public int BaseResaleSum;
    public int ResaleValueWithBonus;
    public float CaseMarketPct = 100f;
    public float CaseMfrMarketPct = 100f;
    public float CombinedMarketMultiplier = 1f;
    public int ClosingDayOffset;
    public int MinFinalBid;
    public int ExpectedFinalBid;
    public int MaxFinalBid;
    public int LooseOpportunityCost;
    public int EstimatedNetProfit;

    public IEnumerable<RigPartChoice> AllCoreChoices()
    {
        if (Case != null) yield return Case;
        if (Motherboard != null) yield return Motherboard;
        if (Cpu != null) yield return Cpu;
        if (Gpu != null) yield return Gpu;
        if (Gpu2 != null) yield return Gpu2;
        if (Ram != null) yield return Ram;
        if (Cooler != null) yield return Cooler;
        if (Psu != null) yield return Psu;
        if (Storage != null) yield return Storage;
    }

    public RigPartChoice GetSlot(RigSlotKind slot)
    {
        return slot switch
        {
            RigSlotKind.Case => Case,
            RigSlotKind.Motherboard => Motherboard,
            RigSlotKind.Cpu => Cpu,
            RigSlotKind.Gpu => Gpu,
            RigSlotKind.Ram => Ram,
            RigSlotKind.Cooler => Cooler,
            RigSlotKind.Psu => Psu,
            RigSlotKind.Storage => Storage,
            _ => null
        };
    }

    public void SetSlot(RigSlotKind slot, RigPartChoice choice)
    {
        switch (slot)
        {
            case RigSlotKind.Case: Case = choice; break;
            case RigSlotKind.Motherboard: Motherboard = choice; break;
            case RigSlotKind.Cpu: Cpu = choice; break;
            case RigSlotKind.Gpu: Gpu = choice; break;
            case RigSlotKind.Ram: Ram = choice; break;
            case RigSlotKind.Cooler: Cooler = choice; break;
            case RigSlotKind.Psu: Psu = choice; break;
            case RigSlotKind.Storage: Storage = choice; break;
        }
    }
}

public static class RigDesignerSolver
{
    private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    // Reflection helpers for internal PartDesc subclasses (PartDescMotherboard, PartDescCase, PartDescCooler)
    private static readonly Assembly GameAsm = typeof(PartDesc).Assembly;
    private static readonly Type MoboType = GameAsm.GetType("PartDescMotherboard");
    private static readonly Type CaseType = GameAsm.GetType("PartDescCase");
    private static readonly Type CoolerType = GameAsm.GetType("PartDescCooler");
    private static readonly Type StorageType = GameAsm.GetType("PartDescStorage");

    private static readonly FieldInfo MoboSocketField = MoboType?.GetField("m_socket", AnyInstance);
    private static readonly FieldInfo MoboSizeField = MoboType?.GetField("m_size", AnyInstance);
    private static readonly FieldInfo MoboRamTypeField = MoboType?.GetField("m_ramType", AnyInstance);
    private static readonly FieldInfo MoboDefaultMemSpeedField = MoboType?.GetField("m_defaultMemorySpeed", AnyInstance);
    private static readonly FieldInfo MoboMemSpeedsField = MoboType?.GetField("m_memorySpeeds", AnyInstance);
    private static readonly FieldInfo MoboSliField = MoboType?.GetField("m_supportSLI", AnyInstance);
    private static readonly FieldInfo MoboCfField = MoboType?.GetField("m_supportCrossfire", AnyInstance);

    private static readonly FieldInfo CaseMoboTypesField = CaseType?.GetField("m_motherboardTypes", AnyInstance);
    private static readonly FieldInfo CaseMaxGpuLenField = CaseType?.GetField("m_maxGPULength", AnyInstance);
    private static readonly FieldInfo CaseMaxFanHeightField = CaseType?.GetField("m_maxCPUFanHeight", AnyInstance);
    private static readonly FieldInfo CaseMaxPsuLenField = CaseType?.GetField("m_maxPSULength", AnyInstance);
    private static readonly FieldInfo CasePsuSizesField = CaseType?.GetField("m_PSUSize", AnyInstance);
    private static readonly FieldInfo CaseMaxRad120Field = CaseType?.GetField("m_maxRadiatorLength120mm", AnyInstance);
    private static readonly FieldInfo CaseMaxRad140Field = CaseType?.GetField("m_maxRadiatorLength140mm", AnyInstance);

    private static readonly FieldInfo CoolerSocketReqField = CoolerType?.GetField("m_socketRequirement", AnyInstance);
    private static readonly FieldInfo CoolerHeightField = CoolerType?.GetField("m_height", AnyInstance);
    private static readonly FieldInfo CoolerSizeField = CoolerType?.GetField("m_size", AnyInstance);
    private static readonly FieldInfo CoolerSlotsField = CoolerType?.GetField("m_slots", AnyInstance);
    private static readonly FieldInfo StorageSizeGbField = StorageType?.GetField("m_sizeGb", AnyInstance);
    private static readonly MethodInfo SlotCanInstallFanOrRadMethod = typeof(Slot).GetMethod("CanInstallFanOrRadiator", AnyInstance);
    private static readonly Dictionary<string, bool> _coolerCaseFitCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, bool> _caseReservoirSupportCache = new(StringComparer.OrdinalIgnoreCase);
    private static FieldInfo _socketReqListField;

    private sealed class CandidatePart
    {
        public PartDesc Part;
        public bool IsOwned;
        public bool IsUsed;
        public int OwnedCount;
        public int EffectiveCost;
    }

    private sealed class GpuSetup
    {
        public CandidatePart Primary;
        public int PrimaryQty = 1;
        public CandidatePart Secondary;
        public int GpuScore;
        public int TotalWattage;
        public int MaxLength;
        public bool NeedsSli;
        public bool NeedsCrossfire;
    }

    private static List<GpuSetup> BuildGpuSetups(List<CandidatePart> prunedGpus, List<CandidatePart> allGpus, bool allowDualGpu)
    {
        List<GpuSetup> setups = new();
        HashSet<string> seenKeys = new(StringComparer.OrdinalIgnoreCase);

        void AddSetup(CandidatePart g1, int qty1, CandidatePart g2)
        {
            if (g1?.Part is not PartDescGPU p1) return;
            PartDescGPU p2 = g2?.Part as PartDescGPU;
            bool isDual = qty1 >= 2 || p2 != null;
            if (isDual && !p1.m_doubleGPU) return;
            if (p2 != null && (!p2.m_doubleGPU ||
                p1.m_useSLI != p2.m_useSLI ||
                p1.m_vramGb != p2.m_vramGb ||
                !string.Equals(p1.m_chipSet, p2.m_chipSet, StringComparison.OrdinalIgnoreCase))) return;

            string key = p2 != null
                ? $"{p1.m_id}:{(g1.IsOwned ? 1 : 0)}+{p2.m_id}:{(g2.IsOwned ? 1 : 0)}"
                : $"{p1.m_id}:{(g1.IsOwned ? 1 : 0)}x{qty1}";
            if (!seenKeys.Add(key)) return;

            int score = isDual
                ? (p2 != null ? Math.Min(CalculateGpuScore(p1, 2), CalculateGpuScore(p2, 2)) : CalculateGpuScore(p1, 2))
                : CalculateGpuScore(p1, 1);

            int watts = p1.m_wattage * qty1 + (p2 != null ? p2.m_wattage : 0);
            int maxLen = p2 != null ? Math.Max(p1.m_length, p2.m_length) : p1.m_length;

            setups.Add(new GpuSetup
            {
                Primary = g1,
                PrimaryQty = qty1,
                Secondary = g2,
                GpuScore = score,
                TotalWattage = watts,
                MaxLength = maxLen,
                NeedsSli = isDual && p1.m_useSLI,
                NeedsCrossfire = isDual && !p1.m_useSLI
            });
        }

        // 1. Single GPU setups
        foreach (CandidatePart g in prunedGpus)
        {
            AddSetup(g, 1, null);
        }

        if (!allowDualGpu)
        {
            return setups;
        }

        // 2. Identical dual GPUs (2x owned or 2x shop) — always split into Primary + Secondary (Qty 1 each) for clear 2-row UI
        foreach (CandidatePart g in prunedGpus)
        {
            if (g.Part is not PartDescGPU gpu || !gpu.m_doubleGPU) continue;
            if (g.IsOwned)
            {
                if (g.OwnedCount >= 2)
                {
                    AddSetup(g, 1, g);
                }
            }
            else
            {
                AddSetup(g, 1, g);
            }
        }

        // 3. Cross-model owned dual GPUs with matching chipset (e.g. 2 different brand Vega 56 cards)
        List<CandidatePart> ownedDualGpus = prunedGpus
            .Where(g => g.IsOwned && g.Part is PartDescGPU gpu && gpu.m_doubleGPU && !string.IsNullOrEmpty(gpu.m_chipSet))
            .ToList();
        for (int i = 0; i < ownedDualGpus.Count; i++)
        {
            PartDescGPU gi = (PartDescGPU)ownedDualGpus[i].Part;
            for (int j = i + 1; j < ownedDualGpus.Count; j++)
            {
                PartDescGPU gj = (PartDescGPU)ownedDualGpus[j].Part;
                if (gi.m_vramGb == gj.m_vramGb &&
                    gi.m_useSLI == gj.m_useSLI &&
                    string.Equals(gi.m_chipSet, gj.m_chipSet, StringComparison.OrdinalIgnoreCase))
                {
                    AddSetup(ownedDualGpus[i], 1, ownedDualGpus[j]);
                }
            }
        }

        // 4. 1x owned GPU + 1x compatible new shop GPU of the same chipset & VRAM
        // Try exact same model, cheapest, highest dual-GPU score, and shortest (for compact cases)
        if (ownedDualGpus.Count > 0 && allGpus != null)
        {
            Dictionary<string, CandidatePart> shopById = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, CandidatePart> cheapestShopByGroup = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, CandidatePart> bestScoreShopByGroup = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> bestScoreValByGroup = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, CandidatePart> shortestShopByGroup = new(StringComparer.OrdinalIgnoreCase);

            static string DualGpuGroupKey(PartDescGPU gpu) => $"{gpu.m_chipSet}|{gpu.m_vramGb}|{(gpu.m_useSLI ? 1 : 0)}";

            foreach (CandidatePart g in allGpus)
            {
                if (g.IsOwned || g.Part is not PartDescGPU gpu || !gpu.m_doubleGPU || string.IsNullOrEmpty(gpu.m_chipSet)) continue;

                string groupKey = DualGpuGroupKey(gpu);

                if (!shopById.ContainsKey(gpu.m_id))
                {
                    shopById[gpu.m_id] = g;
                }

                if (!cheapestShopByGroup.TryGetValue(groupKey, out CandidatePart curCheap) || g.EffectiveCost < curCheap.EffectiveCost)
                {
                    cheapestShopByGroup[groupKey] = g;
                }

                int dualScore = CalculateGpuScore(gpu, 2);
                if (!bestScoreValByGroup.TryGetValue(groupKey, out int curBestScore) ||
                    dualScore > curBestScore ||
                    (dualScore == curBestScore && g.EffectiveCost < bestScoreShopByGroup[groupKey].EffectiveCost))
                {
                    bestScoreValByGroup[groupKey] = dualScore;
                    bestScoreShopByGroup[groupKey] = g;
                }

                if (!shortestShopByGroup.TryGetValue(groupKey, out CandidatePart curShort) ||
                    gpu.m_length < ((PartDescGPU)curShort.Part).m_length ||
                    (gpu.m_length == ((PartDescGPU)curShort.Part).m_length && g.EffectiveCost < curShort.EffectiveCost))
                {
                    shortestShopByGroup[groupKey] = g;
                }
            }

            foreach (CandidatePart ownedGpu in ownedDualGpus)
            {
                PartDescGPU og = (PartDescGPU)ownedGpu.Part;
                string groupKey = DualGpuGroupKey(og);
                if (shopById.TryGetValue(og.m_id, out CandidatePart exactMate))
                {
                    AddSetup(ownedGpu, 1, exactMate);
                }
                if (cheapestShopByGroup.TryGetValue(groupKey, out CandidatePart cheapMate))
                {
                    AddSetup(ownedGpu, 1, cheapMate);
                }
                if (bestScoreShopByGroup.TryGetValue(groupKey, out CandidatePart bestMate))
                {
                    AddSetup(ownedGpu, 1, bestMate);
                }
                if (shortestShopByGroup.TryGetValue(groupKey, out CandidatePart shortMate))
                {
                    AddSetup(ownedGpu, 1, shortMate);
                }
            }
        }

        return setups;
    }

    private static CpuSocket GetMoboSocket(PartDesc mb) =>
        mb != null && MoboSocketField != null ? (CpuSocket)MoboSocketField.GetValue(mb) : default;

    private static MotherboardType GetMoboSize(PartDesc mb) =>
        mb != null && MoboSizeField != null ? (MotherboardType)MoboSizeField.GetValue(mb) : default;

    private static RAMType GetMoboRamType(PartDesc mb) =>
        mb != null && MoboRamTypeField != null ? (RAMType)MoboRamTypeField.GetValue(mb) : default;

    private static int GetMoboDefaultMemorySpeed(PartDesc mb) =>
        mb != null && MoboDefaultMemSpeedField != null ? (int)MoboDefaultMemSpeedField.GetValue(mb) : 0;

    private static List<int> GetMoboMemorySpeeds(PartDesc mb) =>
        mb != null && MoboMemSpeedsField != null ? MoboMemSpeedsField.GetValue(mb) as List<int> : null;

    private static int GetStockRamSpeed(PartDesc mb, PartDescCPU cpu, PartDescRAM ram)
    {
        int speed = GetMoboDefaultMemorySpeed(mb);
        if (cpu != null && cpu.m_defaultMemorySpeed > 0)
        {
            speed = speed > 0 ? Math.Min(speed, cpu.m_defaultMemorySpeed) : cpu.m_defaultMemorySpeed;
        }
        if (ram != null && ram.m_speedMhz > 0)
        {
            speed = speed > 0 ? Math.Min(speed, ram.m_speedMhz) : ram.m_speedMhz;
        }

        List<int> supported = GetMoboMemorySpeeds(mb);
        if (supported != null && supported.Count > 0 && speed > 0)
        {
            int snapped = supported[0];
            foreach (int item in supported)
            {
                if (item > speed)
                {
                    break;
                }
                snapped = item;
            }
            return snapped;
        }

        return speed;
    }

    private static bool GetMoboSupportsSli(PartDesc mb) =>
        mb != null && MoboSliField != null && (bool)MoboSliField.GetValue(mb);

    private static bool GetMoboSupportsCrossfire(PartDesc mb) =>
        mb != null && MoboCfField != null && (bool)MoboCfField.GetValue(mb);

    private static List<MotherboardType> GetCaseMoboTypes(PartDesc pcCase) =>
        pcCase != null && CaseMoboTypesField != null ? CaseMoboTypesField.GetValue(pcCase) as List<MotherboardType> : null;

    private static int GetCaseMaxGpuLength(PartDesc pcCase) =>
        pcCase != null && CaseMaxGpuLenField != null ? (int)CaseMaxGpuLenField.GetValue(pcCase) : 0;

    private static int GetCaseMaxCpuFanHeight(PartDesc pcCase) =>
        pcCase != null && CaseMaxFanHeightField != null ? (int)CaseMaxFanHeightField.GetValue(pcCase) : 0;

    private static int GetCaseMaxPsuLength(PartDesc pcCase) =>
        pcCase != null && CaseMaxPsuLenField != null ? (int)CaseMaxPsuLenField.GetValue(pcCase) : 0;

    private static List<PSUSize> GetCasePsuSizes(PartDesc pcCase) =>
        pcCase != null && CasePsuSizesField != null ? CasePsuSizesField.GetValue(pcCase) as List<PSUSize> : null;

    private static int GetCaseMaxRad120(PartDesc pcCase) =>
        pcCase != null && CaseMaxRad120Field != null && CaseType != null && CaseType.IsInstanceOfType(pcCase)
            ? (int)CaseMaxRad120Field.GetValue(pcCase)
            : 0;

    private static int GetCaseMaxRad140(PartDesc pcCase) =>
        pcCase != null && CaseMaxRad140Field != null && CaseType != null && CaseType.IsInstanceOfType(pcCase)
            ? (int)CaseMaxRad140Field.GetValue(pcCase)
            : 0;

    private static int GetCoolerHeight(PartDesc cooler) =>
        cooler != null && CoolerHeightField != null && CoolerType != null && CoolerType.IsInstanceOfType(cooler)
            ? (int)CoolerHeightField.GetValue(cooler)
            : 0;

    private static int GetCoolerSize(PartDesc cooler) =>
        cooler != null && CoolerSizeField != null && CoolerType != null && CoolerType.IsInstanceOfType(cooler)
            ? (int)CoolerSizeField.GetValue(cooler)
            : 0;

    private static int GetCoolerSlots(PartDesc cooler) =>
        cooler != null && CoolerSlotsField != null && CoolerType != null && CoolerType.IsInstanceOfType(cooler)
            ? Math.Max(1, (int)CoolerSlotsField.GetValue(cooler))
            : 1;

    public static bool CaseSupportsCustomWaterCooling(PartDesc pcCase)
    {
        if (pcCase == null) return true;
        if (_caseReservoirSupportCache.TryGetValue(pcCase.m_id, out bool cached))
        {
            return cached;
        }

        bool supported = true;
        try
        {
            GameObject prefab = PartsDatabase.GetPrefab(pcCase);
            Case caseComp = prefab != null ? prefab.GetComponent<Case>() : null;
            if (caseComp != null)
            {
                supported = caseComp.reservoirSlots != null && caseComp.reservoirSlots.Length > 0;
            }
        }
        catch
        {
            supported = true;
        }

        _caseReservoirSupportCache[pcCase.m_id] = supported;
        return supported;
    }

    public static bool IsCoolerCompatibleWithCase(PartDesc cooler, PartDesc pcCase)
    {
        if (cooler == null || pcCase == null) return true;

        // PartDescCooler.GetCompatiblity checks m_height <= m_maxCPUFanHeight for both air and liquid CPU coolers
        if (cooler.m_type == PartDesc.Type.AIR_COOLER || cooler.m_type == PartDesc.Type.LIQUID_COOLER)
        {
            int maxFan = GetCaseMaxCpuFanHeight(pcCase);
            int height = GetCoolerHeight(cooler);
            if (maxFan > 0 && height > maxFan)
            {
                return false;
            }
        }

        if (cooler.m_type == PartDesc.Type.AIR_COOLER)
        {
            return true;
        }

        if (PartDesc.s_waterCoolingTypes != null && PartDesc.s_waterCoolingTypes.Contains(cooler.m_type))
        {
            if (!CaseSupportsCustomWaterCooling(pcCase))
            {
                return false;
            }
        }

        if (cooler.m_type != PartDesc.Type.LIQUID_COOLER && cooler.m_type != PartDesc.Type.RADIATOR)
        {
            return true;
        }

        string cacheKey = $"{pcCase.m_id}|{cooler.m_id}";
        if (_coolerCaseFitCache.TryGetValue(cacheKey, out bool cached))
        {
            return cached;
        }

        // Fast metadata check against PartDescCase.m_maxRadiatorLength120mm / 140mm
        if (CaseType != null && CaseType.IsInstanceOfType(pcCase))
        {
            int max120 = GetCaseMaxRad120(pcCase);
            int max140 = GetCaseMaxRad140(pcCase);
            int radSize = GetCoolerSize(cooler);
            int radSlots = GetCoolerSlots(cooler);

            if (max120 <= 0 && max140 <= 0)
            {
                _coolerCaseFitCache[cacheKey] = false;
                return false;
            }
            if (radSize == 120 && radSlots > max120)
            {
                _coolerCaseFitCache[cacheKey] = false;
                return false;
            }
            if (radSize == 140 && radSlots > max140)
            {
                _coolerCaseFitCache[cacheKey] = false;
                return false;
            }
            if (radSize == 11 && radSlots > max120 && radSlots > max140)
            {
                _coolerCaseFitCache[cacheKey] = false;
                return false;
            }
        }

        // Exact prefab slot check (matches Case.GetCompatibilityWithPart -> Slot.CanInstallFanOrRadiator)
        bool fits = true;
        try
        {
            GameObject prefab = PartsDatabase.GetPrefab(pcCase);
            Case caseComp = prefab != null ? prefab.GetComponent<Case>() : null;
            if (caseComp != null)
            {
                Slot[] caseRadSlots = caseComp.radiatorSlots;
                if (caseRadSlots == null || caseRadSlots.Length == 0)
                {
                    fits = false;
                }
                else if (SlotCanInstallFanOrRadMethod != null)
                {
                    fits = false;
                    for (int i = 0; i < caseRadSlots.Length; i++)
                    {
                        Slot s = caseRadSlots[i];
                        if (s != null && (bool)SlotCanInstallFanOrRadMethod.Invoke(s, new object[] { caseComp, cooler, caseRadSlots }))
                        {
                            fits = true;
                            break;
                        }
                    }
                }
            }
        }
        catch
        {
            fits = true;
        }

        _coolerCaseFitCache[cacheKey] = fits;
        return fits;
    }

    private static int GetStorageSizeGb(PartDesc storage) =>
        storage != null && StorageSizeGbField != null && StorageType != null && StorageType.IsInstanceOfType(storage)
            ? (int)StorageSizeGbField.GetValue(storage)
            : 0;

    public static List<CpuSocket> GetCoolerSockets(PartDesc cooler)
    {
        if (cooler == null || CoolerSocketReqField == null || CoolerType == null || !CoolerType.IsInstanceOfType(cooler))
        {
            return null;
        }

        object req = CoolerSocketReqField.GetValue(cooler);
        if (req == null)
        {
            return null;
        }

        if (_socketReqListField == null)
        {
            _socketReqListField = req.GetType().GetField("m_sockets", AnyInstance);
        }

        return _socketReqListField?.GetValue(req) as List<CpuSocket>;
    }

    public static bool CoolerSupportsSocket(PartDesc cooler, CpuSocket socket)
    {
        List<CpuSocket> sockets = GetCoolerSockets(cooler);
        if (sockets == null || sockets.Count == 0)
        {
            return true;
        }
        return sockets.Contains(socket);
    }

    public static Dictionary<string, int> GetAvailableOwnedPartCounts(
        OwnedPartsFilter filter = OwnedPartsFilter.PreferUsed,
        int? forJobId = null,
        Dictionary<string, int> softReserved = null)
    {
        return GetAvailableOwnedPartCounts(filter, forJobId, softReserved, out _, out _);
    }

    public static Dictionary<string, int> GetAvailableOwnedPartCounts(
        OwnedPartsFilter filter,
        int? forJobId,
        Dictionary<string, int> softReserved,
        out int excludedByOtherBuilds,
        out Dictionary<string, int> usedCounts)
    {
        excludedByOtherBuilds = 0;
        Dictionary<string, int> counts = new();
        usedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool newOnly = filter == OwnedPartsFilter.NewOnly;

        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            return counts;
        }

        IEnumerable<PartInstance> inv = career.GetInventory();
        if (inv == null)
        {
            return counts;
        }

        List<PartInstance> invList = inv.ToList();
        int currentBuildId = forJobId ?? ShoppingListStore.RigBuildReservationId;
        int reservationQueryJobId = currentBuildId > 0 ? currentBuildId : 0;
        Dictionary<PartInstance, ShoppingListStore.InventoryReservation> reservations =
            ShoppingListStore.BuildInventoryReservations(reservationQueryJobId, invList);

        Dictionary<string, int> hardExcludedFromInv = new(StringComparer.OrdinalIgnoreCase);

        foreach (PartInstance pi in invList)
        {
            if (pi == null || pi.IsBroken() || pi.GetJobId() != 0)
            {
                continue;
            }

            if (newOnly && !pi.IsNew())
            {
                continue;
            }

            if (reservations.TryGetValue(pi, out ShoppingListStore.InventoryReservation res) && res != null)
            {
                if (res.JobId != 0 && res.JobId != currentBuildId)
                {
                    excludedByOtherBuilds++;
                    PartDesc exDesc = pi.GetPart();
                    if (exDesc != null && !string.IsNullOrEmpty(exDesc.m_id))
                    {
                        hardExcludedFromInv.TryGetValue(exDesc.m_id, out int exCur);
                        hardExcludedFromInv[exDesc.m_id] = exCur + 1;
                    }
                    continue;
                }
            }

            PartDesc desc = pi.GetPart();
            if (desc == null || desc.IsOneTimePurchase())
            {
                continue;
            }

            counts.TryGetValue(desc.m_id, out int cur);
            counts[desc.m_id] = cur + 1;
            if (!pi.IsNew())
            {
                usedCounts.TryGetValue(desc.m_id, out int uCur);
                usedCounts[desc.m_id] = uCur + 1;
            }
        }

        // Empty cases in cupboard/benches are not in career.GetInventory(), so deduct other builds' hard reservations here too
        Dictionary<string, int> workshopCases = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> workshopUsedCases = new(StringComparer.OrdinalIgnoreCase);
        AddOwnedEmptyCasesFromWorkshop(workshopCases, workshopUsedCases, newOnly, career);
        if (workshopCases.Count > 0)
        {
            Dictionary<string, int> otherHardReserved = ShoppingListStore.GetOtherBuildsReservedOwnedCounts(currentBuildId);
            foreach (KeyValuePair<string, int> kv in workshopCases)
            {
                otherHardReserved.TryGetValue(kv.Key, out int totalOtherReserved);
                hardExcludedFromInv.TryGetValue(kv.Key, out int alreadyDeducted);
                int extraReserved = Math.Max(0, totalOtherReserved - alreadyDeducted);
                int deducted = Math.Min(kv.Value, extraReserved);
                excludedByOtherBuilds += deducted;
                int avail = kv.Value - deducted;
                if (avail > 0)
                {
                    counts.TryGetValue(kv.Key, out int cur);
                    counts[kv.Key] = cur + avail;

                    workshopUsedCases.TryGetValue(kv.Key, out int usedCaseCount);
                    int availUsed = Math.Max(0, usedCaseCount - deducted);
                    if (availUsed > 0)
                    {
                        usedCounts.TryGetValue(kv.Key, out int uCur);
                        usedCounts[kv.Key] = uCur + availUsed;
                    }
                }
            }
        }

        // Deduct parts soft-reserved by other open Rig Designer build tabs (not yet hard-tagged in ShoppingListStore)
        if (softReserved != null && softReserved.Count > 0)
        {
            foreach (KeyValuePair<string, int> kv in softReserved)
            {
                if (kv.Value <= 0 || !counts.TryGetValue(kv.Key, out int avail) || avail <= 0)
                {
                    continue;
                }
                int deducted = Math.Min(avail, kv.Value);
                excludedByOtherBuilds += deducted;
                int left = avail - deducted;
                if (left > 0)
                {
                    counts[kv.Key] = left;
                    if (usedCounts.TryGetValue(kv.Key, out int uAvail) && uAvail > 0)
                    {
                        int uLeft = Math.Max(0, Math.Min(left, uAvail - deducted));
                        if (uLeft > 0) usedCounts[kv.Key] = uLeft;
                        else usedCounts.Remove(kv.Key);
                    }
                }
                else
                {
                    counts.Remove(kv.Key);
                    usedCounts.Remove(kv.Key);
                }
            }
        }

        return counts;
    }

    private static void AddOwnedEmptyCasesFromWorkshop(
        Dictionary<string, int> counts,
        Dictionary<string, int> usedCounts,
        bool newOnly,
        CareerStatus career)
    {
        WorkshopController workshop = WorkshopController.Get();
        SaveLoadSystem slsys = workshop != null ? workshop.slsys : null;
        if (slsys == null)
        {
            return;
        }

        HashSet<PartInstance> seenCases = new();

        void TryCountComputerCase(ComputerSave comp)
        {
            if (comp == null || comp.caseID == null || comp.caseID.IsBroken())
            {
                return;
            }
            if ((comp.m_status != null && comp.m_status.jobID != 0) || comp.caseID.GetJobId() != 0)
            {
                return;
            }
            if (career != null && career.GetAuction(comp) != null)
            {
                return;
            }
            if (!comp.IsEmptyCase())
            {
                return;
            }
            if (newOnly && !comp.caseID.IsNew())
            {
                return;
            }
            if (!seenCases.Add(comp.caseID))
            {
                return;
            }

            PartDesc desc = comp.caseID.GetPart();
            if (desc == null || desc.m_type != PartDesc.Type.CASE || desc.IsOneTimePurchase())
            {
                return;
            }

            counts.TryGetValue(desc.m_id, out int cur);
            counts[desc.m_id] = cur + 1;
            if (!comp.caseID.IsNew())
            {
                usedCounts.TryGetValue(desc.m_id, out int uCur);
                usedCounts[desc.m_id] = uCur + 1;
            }
        }

        // 1. Cupboard (computer storage)
        if (slsys.localSaveGame?.computersInStorage != null)
        {
            foreach (ComputerSave comp in slsys.localSaveGame.computersInStorage)
            {
                TryCountComputerCase(comp);
            }
        }

        // 2. Hallway delivery slots and storage bench slots
        if (slsys.benchSlots != null)
        {
            foreach (BenchSlot slot in slsys.benchSlots)
            {
                if (slot == null)
                {
                    continue;
                }
                if (slot.m_type != BenchSlot.Type.DELIVERY && slot.m_type != BenchSlot.Type.STORAGE)
                {
                    continue;
                }
                if (slot.GetCaseInSlot() == null)
                {
                    continue;
                }
                TryCountComputerCase(slot.GetComputer());
            }
        }
    }

    public static List<PartDesc> GetShopAvailableParts(PartDesc.Type type)
    {
        CareerStatus career = CareerStatus.Get();
        List<PartDesc> result = new();
        IEnumerable<PartDesc> all = PartsDatabase.GetAllParts();
        if (all == null)
        {
            return result;
        }

        foreach (PartDesc p in all)
        {
            if (p == null || p.m_type != type || !p.m_inShop || p.m_price <= 0 || p.IsOneTimePurchase())
            {
                continue;
            }

            if (career == null || career.IsAvailableInShop(p))
            {
                result.Add(p);
            }
        }

        return result;
    }

    private static List<CandidatePart> BuildCandidates(
        PartDesc.Type type,
        Dictionary<string, int> ownedCounts,
        bool useOwned,
        Dictionary<string, int> usedCounts = null)
    {
        List<CandidatePart> list = new();

        if (useOwned && ownedCounts != null)
        {
            foreach (KeyValuePair<string, int> kv in ownedCounts)
            {
                if (kv.Value <= 0) continue;
                PartDesc p = PartsDatabase.GetDesc(kv.Key);
                if (p == null || p.m_type != type) continue;
                bool isUsed = usedCounts != null && usedCounts.TryGetValue(kv.Key, out int u) && u > 0;
                list.Add(new CandidatePart
                {
                    Part = p,
                    IsOwned = true,
                    IsUsed = isUsed,
                    OwnedCount = kv.Value,
                    EffectiveCost = 0
                });
            }
        }

        foreach (PartDesc p in GetShopAvailableParts(type))
        {
            list.Add(new CandidatePart
            {
                Part = p,
                IsOwned = false,
                IsUsed = false,
                OwnedCount = 0,
                EffectiveCost = p.m_price
            });
        }

        return list;
    }

    public static int CalculateCpuScore(PartDescCPU cpu, int memChannels, int ramSpeed)
    {
        if (cpu == null) return 0;
        int channels = Mathf.Clamp(memChannels, 1, Math.Max(1, cpu.m_maxMemoryChannels));
        int speed = ramSpeed > 0 ? ramSpeed : cpu.m_defaultMemorySpeed;
        float test = cpu.Test(cpu.m_freqMhz, channels, speed);
        int minScore = OverclockConstants.s_min3DMarkCPU;
        return Math.Max(minScore, (int)(298f * test));
    }

    public static int CalculateGpuScore(PartDescGPU gpu, int numGpus = 1)
    {
        if (gpu == null) return 0;
        int count = Mathf.Clamp(numGpus, 1, 2);
        float t1 = gpu.Test(gpu.m_coreClockFreq, gpu.m_memClockFreq, 1, count);
        float t2 = gpu.Test(gpu.m_coreClockFreq, gpu.m_memClockFreq, 2, count);
        if (t1 <= 0.0001f || t2 <= 0.0001f) return OverclockConstants.s_min3DMarkGPU;
        int score = (int)(328f / (1f / t1 + 1f / t2));
        return Math.Max(OverclockConstants.s_min3DMarkGPU, score);
    }

    public static int Combine3DMark(int gpuScore, int cpuScore)
    {
        if (gpuScore <= 0 || cpuScore <= 0) return 0;
        return (int)(1f / (0.85f / gpuScore + 0.15f / cpuScore));
    }

    public static RigDesignResult Solve(RigDesignRequest request)
    {
        if (request == null)
        {
            return new RigDesignResult { Success = false, StatusMessage = "Invalid request." };
        }

        int? buildId = request.LinkedJobId ?? request.SessionId;
        int excludedByOtherBuilds = 0;
        Dictionary<string, int> owned = GetAvailableOwnedPartCounts(
            request.OwnedFilter,
            buildId,
            request.SoftReservedOwnedParts,
            out excludedByOtherBuilds,
            out Dictionary<string, int> ownedUsed);

        List<CandidatePart> allGpuCandidates = BuildCandidates(PartDesc.Type.GPU, owned, useOwned: true, ownedUsed);
        List<CandidatePart> cpus = GetCandidatesForSlot(RigSlotKind.Cpu, request, owned,
            () => BuildCandidates(PartDesc.Type.CPU, owned, useOwned: true, ownedUsed));
        List<CandidatePart> gpus = GetCandidatesForSlot(RigSlotKind.Gpu, request, owned,
            () => allGpuCandidates);
        List<CandidatePart> mobos = GetCandidatesForSlot(RigSlotKind.Motherboard, request, owned,
            () => BuildCandidates(PartDesc.Type.MOTHERBOARD, owned, useOwned: true, ownedUsed));
        List<CandidatePart> rams = GetCandidatesForSlot(RigSlotKind.Ram, request, owned,
            () => BuildCandidates(PartDesc.Type.RAM, owned, useOwned: true, ownedUsed));
        List<CandidatePart> cases = GetCandidatesForSlot(RigSlotKind.Case, request, owned,
            () => BuildCandidates(PartDesc.Type.CASE, owned, useOwned: true, ownedUsed));
        List<CandidatePart> psus = GetCandidatesForSlot(RigSlotKind.Psu, request, owned,
            () => BuildCandidates(PartDesc.Type.PSU, owned, useOwned: true, ownedUsed));
        List<CandidatePart> coolers = GetCandidatesForSlot(RigSlotKind.Cooler, request, owned,
            () => BuildCandidates(PartDesc.Type.AIR_COOLER, owned, useOwned: true, ownedUsed)
                .Concat(BuildCandidates(PartDesc.Type.LIQUID_COOLER, owned, useOwned: true, ownedUsed))
                .ToList());
        List<CandidatePart> storages = GetCandidatesForSlot(RigSlotKind.Storage, request, owned,
            () => BuildCandidates(PartDesc.Type.HDD, owned, useOwned: true, ownedUsed)
                .Concat(BuildCandidates(PartDesc.Type.SSD, owned, useOwned: true, ownedUsed))
                .Concat(BuildCandidates(PartDesc.Type.M2, owned, useOwned: true, ownedUsed))
                .ToList());

        if (cpus.Count == 0 || gpus.Count == 0 || mobos.Count == 0 || rams.Count == 0 ||
            cases.Count == 0 || psus.Count == 0 || coolers.Count == 0 || storages.Count == 0)
        {
            return new RigDesignResult
            {
                Success = false,
                StatusMessage = "Missing unlocked parts in at least one required category."
            };
        }

        // Enforce hardware floors from job objectives (InstallPart, CanPlay, RAM/Storage, AIO, DualGPU) before pruning
        if (request.MinCpuTest > 0f && !request.PinnedSlots.ContainsKey(RigSlotKind.Cpu))
        {
            cpus = cpus.Where(c => c.Part is PartDescCPU cp && cp.Test() >= request.MinCpuTest).ToList();
        }
        if ((request.MinVramGb > 0 || request.MinGpuTest1 > 0f) && !request.PinnedSlots.ContainsKey(RigSlotKind.Gpu))
        {
            gpus = gpus.Where(g => g.Part is PartDescGPU gp &&
                gp.m_vramGb >= request.MinVramGb &&
                gp.Test() >= request.MinGpuTest1).ToList();
            allGpuCandidates = allGpuCandidates.Where(g => g.Part is PartDescGPU gp &&
                gp.m_vramGb >= request.MinVramGb &&
                gp.Test() >= request.MinGpuTest1).ToList();
        }
        if (request.MinMoboQuality > 0f && !request.PinnedSlots.ContainsKey(RigSlotKind.Motherboard))
        {
            mobos = mobos.Where(m => m.Part != null && m.Part.GetQuality() >= request.MinMoboQuality).ToList();
        }
        if (request.MinCaseQuality > 0f && !request.PinnedSlots.ContainsKey(RigSlotKind.Case))
        {
            cases = cases.Where(c => c.Part != null && c.Part.GetQuality() >= request.MinCaseQuality).ToList();
        }
        if (request.MinPsuWattage > 0 && !request.PinnedSlots.ContainsKey(RigSlotKind.Psu))
        {
            psus = psus.Where(p => p.Part is PartDescPSU pp && pp.m_wattage >= request.MinPsuWattage).ToList();
        }
        if ((request.RequiredCoolerType.HasValue || request.MinCoolerQuality > 0f) && !request.PinnedSlots.ContainsKey(RigSlotKind.Cooler))
        {
            coolers = coolers.Where(c => c.Part != null &&
                (!request.RequiredCoolerType.HasValue || c.Part.m_type == request.RequiredCoolerType.Value) &&
                c.Part.GetQuality() >= request.MinCoolerQuality).ToList();
        }
        if (request.MinRamStickGb > 0 && !request.PinnedSlots.ContainsKey(RigSlotKind.Ram))
        {
            rams = rams.Where(r => r.Part is PartDescRAM pr && pr.m_sizeGb >= request.MinRamStickGb).ToList();
        }
        if ((request.RequiredStorageType.HasValue || request.MinStorageGb > 0) && !request.PinnedSlots.ContainsKey(RigSlotKind.Storage))
        {
            storages = storages.Where(s => s.Part != null &&
                (!request.RequiredStorageType.HasValue || s.Part.m_type == request.RequiredStorageType.Value) &&
                GetStorageSizeGb(s.Part) >= request.MinStorageGb).ToList();
        }

        Dictionary<CpuSocket, List<CandidatePart>> mobosBySocket = new();
        foreach (CandidatePart m in mobos)
        {
            if (m.Part == null || MoboType == null || !MoboType.IsInstanceOfType(m.Part)) continue;
            CpuSocket sock = GetMoboSocket(m.Part);
            if (!mobosBySocket.TryGetValue(sock, out List<CandidatePart> list))
            {
                list = new List<CandidatePart>();
                mobosBySocket[sock] = list;
            }
            list.Add(m);
        }

        if (cpus.Count == 0 || gpus.Count == 0 || mobos.Count == 0 || rams.Count == 0 ||
            cases.Count == 0 || psus.Count == 0 || coolers.Count == 0 || storages.Count == 0)
        {
            return new RigDesignResult
            {
                Success = false,
                StatusMessage = !string.IsNullOrEmpty(request.RequiredProgramLabel)
                    ? $"No unlocked parts meet {request.RequiredProgramLabel} requirements."
                    : "Missing compatible parts for the specified requirements."
            };
        }

        bool allowDualGpu = request.AllowDualGpu || request.RequireDualGpu;
        List<CandidatePart> prunedCpus = request.PinnedSlots.ContainsKey(RigSlotKind.Cpu) ? cpus : PruneCpus(cpus, request.RequiredBrand);
        List<CandidatePart> prunedGpus = request.PinnedSlots.ContainsKey(RigSlotKind.Gpu) ? gpus : PruneGpus(gpus, request.RequiredBrand, allowDualGpu);
        List<GpuSetup> gpuSetups = BuildGpuSetups(prunedGpus, allGpuCandidates, allowDualGpu);
        if (request.RequireDualGpu)
        {
            gpuSetups = gpuSetups.Where(s => s.PrimaryQty >= 2 || s.Secondary != null).ToList();
        }
        List<CandidatePart> sortedStorages = storages
            .OrderBy(s => s.EffectiveCost)
            .ThenByDescending(s => s.IsOwned ? s.Part.m_sellPrice : 0)
            .Take(8)
            .ToList();

        int targetScore = request.Mode == RigSolverMode.MaxPCBayProfit
            ? (CareerConstants.s_benchmarkForMaxBonus > 0 ? CareerConstants.s_benchmarkForMaxBonus : 10000)
            : request.Target3DMark;

        string preferredCaseId = (request.Mode == RigSolverMode.MaxPCBayProfit ||
            (request.PinnedSlots != null && request.PinnedSlots.ContainsKey(RigSlotKind.Case)))
            ? null
            : Plugin.PreferredCaseId;

        RigDesignResult bestResult = RunSolveSearch(
            request,
            owned,
            prunedCpus,
            gpuSetups,
            mobosBySocket,
            rams,
            cases,
            psus,
            coolers,
            storages,
            sortedStorages,
            targetScore,
            preferredCaseId);

        if (bestResult == null && !string.IsNullOrEmpty(preferredCaseId))
        {
            bestResult = RunSolveSearch(
                request,
                owned,
                prunedCpus,
                gpuSetups,
                mobosBySocket,
                rams,
                cases,
                psus,
                coolers,
                storages,
                sortedStorages,
                targetScore,
                preferredCaseId: null);
        }

        if (bestResult == null)
        {
            return new RigDesignResult
            {
                Success = false,
                StatusMessage = request.MaxBudget > 0
                    ? $"No compatible rig found meeting 3DMark {request.Target3DMark} within ${request.MaxBudget}."
                    : $"No compatible rig found meeting 3DMark {request.Target3DMark} with unlocked parts."
            };
        }

        // In MaxBudget mode, upgrade supporting slots (Cooler, Storage, PSU, Motherboard, Case) with remaining budget
        if (request.Mode == RigSolverMode.MaxBudget)
        {
            UpgradeSupportingPartsWithinBudget(bestResult, request, coolers, storages, psus, mobos, cases, owned, preferredCaseId);
        }

        string multiTag = bestResult.IsDualGpu ? $" [{bestResult.MultiGpuLabel}]" : "";
        if (request.Mode == RigSolverMode.MaxPCBayProfit)
        {
            int maxBonusScore = CareerConstants.s_benchmarkForMaxBonus > 0 ? CareerConstants.s_benchmarkForMaxBonus : 10000;
            int noBonusScore = CareerConstants.s_benchmarkForNoBonus > 0 ? CareerConstants.s_benchmarkForNoBonus : 1000;
            int maxPct = CareerConstants.s_maxBenchmarkBonusPercentage > 0 ? CareerConstants.s_maxBenchmarkBonusPercentage : 200;
            float benchRatio = bestResult.Total3DMark > noBonusScore
                ? Mathf.Min(1f, (float)(bestResult.Total3DMark - noBonusScore) / (float)(maxBonusScore - noBonusScore))
                : 0f;
            float benchMult = 1f + benchRatio * maxPct / 100f;
            float maxMult = 1f + maxPct / 100f;
            string sign = bestResult.EstimatedNetProfit >= 0 ? "+" : "-";
            int absProfit = Math.Abs(bestResult.EstimatedNetProfit);
            bool cpuBottlenecked = bestResult.GpuScore >= maxBonusScore && bestResult.CpuScore < maxBonusScore;

            if (bestResult.EstimatedNetProfit <= 0)
            {
                bestResult.WarningMessage =
                    $"Warning: Not profitable (est. {sign}${absProfit}) — wait for more owned/used PCBay parts or a higher Case market.";
                bestResult.StatusMessage = bestResult.WarningMessage;
            }
            else if (bestResult.Total3DMark >= maxBonusScore)
            {
                bestResult.StatusMessage =
                    $"Optimal PCBay flip{multiTag}: est. +${absProfit} profit (bid ~${bestResult.ExpectedFinalBid}, {bestResult.Total3DMark} 3DMark, {maxMult:0.00}x max bonus).";
            }
            else if (benchRatio >= 0.90f)
            {
                string limitNote = cpuBottlenecked ? " — CPU-limited" : "";
                bestResult.StatusMessage =
                    $"Strong PCBay flip{multiTag}: est. +${absProfit} profit ({bestResult.Total3DMark} 3DMark, {benchMult:0.00}x/{maxMult:0.00}x bonus{limitNote}).";
            }
            else
            {
                if (bestResult.OwnedPartCount == 0 || bestResult.OutOfPocketCost > 0)
                {
                    string hint = cpuBottlenecked
                        ? $"CPU-bottlenecked (GPU {bestResult.GpuScore} / CPU {bestResult.CpuScore}); wait for a stronger owned CPU."
                        : (bestResult.IsDualGpu
                            ? "not maxing profit; wait for stronger owned GPU/CPU."
                            : "not maxing profit; wait for stronger owned GPU/CPU or dual-GPU pair.");
                    bestResult.WarningMessage =
                        $"Warning: Below {maxBonusScore} 3DMark ({bestResult.Total3DMark}, {benchMult:0.00}x/{maxMult:0.00}x bonus) — {hint}";
                    bestResult.StatusMessage = bestResult.WarningMessage;
                }
                else
                {
                    bestResult.WarningMessage =
                        $"Low-end all-used flip ({bestResult.Total3DMark} 3DMark, {benchMult:0.00}x/{maxMult:0.00}x): est. +${absProfit} — good clearance, or save parts for a {maxBonusScore}+ build.";
                    bestResult.StatusMessage = bestResult.WarningMessage;
                }
            }
        }
        else
        {
            bestResult.StatusMessage = request.Mode switch
            {
                RigSolverMode.MinCost => $"Min-cost rig found{multiTag} (${bestResult.OutOfPocketCost} out of pocket, {bestResult.Total3DMark} 3DMark).",
                RigSolverMode.MaxBudget => $"Best rig within budget{multiTag} (${bestResult.InvoiceBudgetCost} invoice / ${bestResult.OutOfPocketCost} cash, {bestResult.Total3DMark} 3DMark).",
                _ => "Rig solved."
            };
        }

        bestResult.ExcludedOwnedByOtherBuilds = excludedByOtherBuilds;
        if (excludedByOtherBuilds > 0 && string.IsNullOrEmpty(bestResult.WarningMessage))
        {
            bestResult.StatusMessage += $"  ({excludedByOtherBuilds} owned part(s) reserved by other build(s))";
        }

        return bestResult;
    }

    private static RigDesignResult RunSolveSearch(
        RigDesignRequest request,
        Dictionary<string, int> owned,
        List<CandidatePart> prunedCpus,
        List<GpuSetup> gpuSetups,
        Dictionary<CpuSocket, List<CandidatePart>> mobosBySocket,
        List<CandidatePart> rams,
        List<CandidatePart> cases,
        List<CandidatePart> psus,
        List<CandidatePart> coolers,
        List<CandidatePart> storages,
        List<CandidatePart> sortedStorages,
        int targetScore,
        string preferredCaseId)
    {
        PartDesc pinnedCase = request.PinnedSlots != null && request.PinnedSlots.TryGetValue(RigSlotKind.Case, out RigPartChoice pCase) ? pCase?.Part : null;
        PartDesc pinnedCooler = request.PinnedSlots != null && request.PinnedSlots.TryGetValue(RigSlotKind.Cooler, out RigPartChoice pCooler) ? pCooler?.Part : null;
        List<CandidatePart> prunedCases = pinnedCase != null
            ? cases
            : PruneCases(cases, request.Mode, request.RequiredBrand, preferredCaseId, pinnedCooler, request.RequiredCoolerType == PartDesc.Type.LIQUID_COOLER);
        bool hasAnyOwnedCase = prunedCases.Any(c => c.IsOwned);
        bool hasBrandReq = !string.IsNullOrEmpty(request.RequiredBrand) && request.RequiredBrandCount > 0;
        bool hasDualSli = request.AllowDualGpu && gpuSetups.Any(g => g.NeedsSli);
        bool hasDualCf = request.AllowDualGpu && gpuSetups.Any(g => g.NeedsCrossfire);

        RigDesignResult bestResult = null;
        double bestObjective = double.NegativeInfinity;

        foreach (CandidatePart cpuCand in prunedCpus)
        {
            PartDescCPU cpu = cpuCand.Part as PartDescCPU;
            if (cpu == null || !mobosBySocket.TryGetValue(cpu.m_socket, out List<CandidatePart> compatMobos))
            {
                continue;
            }

            // Try best overall mobo, plus best CrossFire/SLI mobos (when dual-GPU is enabled), plus RequiredBrand mobo
            List<CandidatePart> moboOptions = new();
            CandidatePart defaultMobo = PickBestMobo(compatMobos, request.Mode);
            if (defaultMobo != null) moboOptions.Add(defaultMobo);
            if (hasDualCf)
            {
                CandidatePart cfMobo = PickBestMobo(compatMobos.Where(m => GetMoboSupportsCrossfire(m.Part)).ToList(), request.Mode);
                if (cfMobo != null && !moboOptions.Contains(cfMobo)) moboOptions.Add(cfMobo);
            }
            if (hasDualSli)
            {
                CandidatePart sliMobo = PickBestMobo(compatMobos.Where(m => GetMoboSupportsSli(m.Part)).ToList(), request.Mode);
                if (sliMobo != null && !moboOptions.Contains(sliMobo)) moboOptions.Add(sliMobo);
            }
            if (hasBrandReq)
            {
                CandidatePart brandMobo = PickBestMobo(
                    compatMobos.Where(m => MatchesBrand(m.Part, request.RequiredBrand)).ToList(),
                    request.Mode);
                if (brandMobo != null && !moboOptions.Contains(brandMobo))
                {
                    moboOptions.Add(brandMobo);
                }
            }

            foreach (CandidatePart moboCand in moboOptions)
            {
                PartDesc mb = moboCand.Part;
                bool mbSli = GetMoboSupportsSli(mb);
                bool mbCf = GetMoboSupportsCrossfire(mb);

                CandidatePart ramCand = PickBestRam(rams, GetMoboRamType(mb), request.Mode, request.MinRamGb, request.MinRamSticks, cpu.m_maxMemoryChannels, out int ramQty);
                if (hasBrandReq)
                {
                    CandidatePart brandRam = PickBestRam(
                        rams.Where(r => MatchesBrand(r.Part, request.RequiredBrand)).ToList(),
                        GetMoboRamType(mb),
                        request.Mode,
                        request.MinRamGb,
                        request.MinRamSticks,
                        cpu.m_maxMemoryChannels,
                        out int brandRamQty);
                    if (brandRam != null && ramCand != null && !MatchesBrand(mb, request.RequiredBrand) &&
                        brandRam.EffectiveCost * brandRamQty <= ramCand.EffectiveCost * ramQty + 30)
                    {
                        ramCand = brandRam;
                        ramQty = brandRamQty;
                    }
                }
                if (ramCand == null) continue;
                PartDescRAM ram = (PartDescRAM)ramCand.Part;
                if (ramQty < 2 && ramCand.IsOwned && ramCand.OwnedCount >= 2 && cpu.m_maxMemoryChannels >= 2)
                {
                    ramQty = 2;
                }

                int stockRamSpeed = GetStockRamSpeed(mb, cpu, ram);
                int cpuScore = CalculateCpuScore(cpu, ramQty, stockRamSpeed);
                if (targetScore > 0 && request.Mode == RigSolverMode.MinCost)
                {
                    if (cpuScore / 0.15f < targetScore)
                    {
                        continue;
                    }
                }

                List<CandidatePart> coolerOptions = new();
                CandidatePart defaultCooler = PickBestCooler(coolers, cpu.m_socket, request.Mode, pinnedCase);
                if (defaultCooler != null) coolerOptions.Add(defaultCooler);

                // If Case & Cooler aren't pinned and the default cooler doesn't fit the preferred/owned case (or any pruned case),
                // also try the best cooler that fits the preferred/owned case or any pruned case.
                if (pinnedCase == null && pinnedCooler == null && defaultCooler != null)
                {
                    if (!string.IsNullOrEmpty(preferredCaseId))
                    {
                        CandidatePart prefCaseCand = prunedCases.FirstOrDefault(c => IsPreferredCase(c.Part, preferredCaseId));
                        if (prefCaseCand != null && !IsCoolerCompatibleWithCase(defaultCooler.Part, prefCaseCand.Part))
                        {
                            CandidatePart prefCooler = PickBestCooler(coolers, cpu.m_socket, request.Mode, prefCaseCand.Part);
                            if (prefCooler != null && !coolerOptions.Contains(prefCooler)) coolerOptions.Add(prefCooler);
                        }
                    }

                    CandidatePart bestOwnedCase = prunedCases.FirstOrDefault(c => c.IsOwned);
                    if (bestOwnedCase != null && !IsCoolerCompatibleWithCase(defaultCooler.Part, bestOwnedCase.Part))
                    {
                        CandidatePart ownedCaseCooler = PickBestCooler(coolers, cpu.m_socket, request.Mode, bestOwnedCase.Part);
                        if (ownedCaseCooler != null && !coolerOptions.Contains(ownedCaseCooler)) coolerOptions.Add(ownedCaseCooler);
                    }

                    if (!prunedCases.Any(c => IsCoolerCompatibleWithCase(defaultCooler.Part, c.Part)))
                    {
                        CandidatePart fittingCooler = PickBestCooler(
                            coolers.Where(cl => prunedCases.Any(ca => IsCoolerCompatibleWithCase(cl.Part, ca.Part))).ToList(),
                            cpu.m_socket,
                            request.Mode);
                        if (fittingCooler != null && !coolerOptions.Contains(fittingCooler)) coolerOptions.Add(fittingCooler);
                    }
                }
                if (coolerOptions.Count == 0) continue;

                CandidatePart storageCand = request.Mode == RigSolverMode.MaxPCBayProfit
                    ? storages.OrderByDescending(s => s.IsOwned ? s.Part.m_sellPrice : -s.Part.m_price).FirstOrDefault()
                    : sortedStorages.FirstOrDefault();
                if (storageCand == null) continue;

                foreach (CandidatePart coolerCand in coolerOptions)
                {
                PartDesc cooler = coolerCand.Part;

                foreach (GpuSetup gpuSetup in gpuSetups)
                {
                    if (gpuSetup.NeedsSli && !mbSli) continue;
                    if (gpuSetup.NeedsCrossfire && !mbCf) continue;

                    CandidatePart gpuCand = gpuSetup.Primary;
                    PartDescGPU gpu = gpuCand.Part as PartDescGPU;
                    if (gpu == null) continue;

                    int gpuScore = gpuSetup.GpuScore;
                    int totalScore = Combine3DMark(gpuScore, cpuScore);

                    if (request.Mode == RigSolverMode.MinCost && targetScore > 0 && totalScore < targetScore)
                    {
                        continue;
                    }

                    int neededWatts = cpu.m_wattage + gpuSetup.TotalWattage + 100;

                    CandidatePart primaryCase = PickBestCase(prunedCases, mb, gpuSetup.MaxLength, cooler, request.Mode, preferredCaseId);
                    if (primaryCase == null) continue;

                    // In PCBay Profit mode, also evaluate the best high-market shop case alongside an owned case
                    // (a low-market owned case like 88% NZXT can lose far more profit than buying a 114% new case)
                    List<CandidatePart> caseOptions = new List<CandidatePart> { primaryCase };
                    if (request.Mode == RigSolverMode.MaxPCBayProfit && primaryCase.IsOwned)
                    {
                        CandidatePart bestShopCase = PickBestCase(
                            prunedCases.Where(c => !c.IsOwned).ToList(),
                            mb, gpuSetup.MaxLength, cooler, request.Mode, preferredCaseId: null);
                        if (bestShopCase != null)
                        {
                            caseOptions.Add(bestShopCase);
                        }
                    }

                    foreach (CandidatePart caseOption in caseOptions)
                    {
                        CandidatePart caseCand = caseOption;
                        PartDesc pcCase = caseCand.Part;

                        CandidatePart psuCand = PickBestPsu(psus, pcCase, neededWatts, request.Mode);
                        if (psuCand == null && IsPreferredCase(pcCase, preferredCaseId))
                        {
                            CandidatePart fallbackCase = PickBestCase(
                                prunedCases.Where(c => !IsPreferredCase(c.Part, preferredCaseId)).ToList(),
                                mb, gpuSetup.MaxLength, cooler, request.Mode, preferredCaseId: null);
                            if (fallbackCase != null)
                            {
                                caseCand = fallbackCase;
                                pcCase = caseCand.Part;
                                psuCand = PickBestPsu(psus, pcCase, neededWatts, request.Mode);
                            }
                        }
                        if (psuCand == null) continue;

                        // If brand requirement isn't met yet, try swapping cheapest filler slot (Storage/Cooler/PSU/Case/RAM) to RequiredBrand
                        CandidatePart chosenRam = ramCand;
                        CandidatePart chosenCooler = coolerCand;
                        CandidatePart chosenStorage = storageCand;
                        CandidatePart chosenCase = caseCand;
                        CandidatePart chosenPsu = psuCand;

                        if (hasBrandReq)
                        {
                            int count = CountBrandMatches(request.RequiredBrand,
                                chosenCase, moboCand, cpuCand, gpuCand, gpuSetup.PrimaryQty, gpuSetup.Secondary,
                                chosenRam, ramQty, chosenCooler, chosenPsu, chosenStorage);

                            if (count < request.RequiredBrandCount)
                            {
                                // Try swapping non-core slots to RequiredBrand in ascending extra-cost order
                                TrySwapSlotForBrand(ref chosenStorage, storages, request.RequiredBrand, request.Mode, ref count, request.RequiredBrandCount);
                                TrySwapSlotForBrand(ref chosenCooler, coolers.Where(c => c.Part != null && CoolerType != null && CoolerType.IsInstanceOfType(c.Part) && CoolerSupportsSocket(c.Part, cpu.m_socket) && IsCoolerCompatibleWithCase(c.Part, chosenCase.Part)).ToList(), request.RequiredBrand, request.Mode, ref count, request.RequiredBrandCount);
                                TrySwapSlotForBrand(ref chosenRam, rams.Where(r => r.Part is PartDescRAM pr && pr.m_ramType == GetMoboRamType(mb) && pr.m_sizeGb * ramQty >= request.MinRamGb).ToList(), request.RequiredBrand, request.Mode, ref count, request.RequiredBrandCount);
                                TrySwapSlotForBrand(ref chosenPsu, psus.Where(p => p.Part is PartDescPSU pp && pp.m_wattage >= neededWatts).ToList(), request.RequiredBrand, request.Mode, ref count, request.RequiredBrandCount);
                                if (count < request.RequiredBrandCount)
                                {
                                    CandidatePart brandCase = PickBestCase(
                                        prunedCases.Where(c => MatchesBrand(c.Part, request.RequiredBrand)).ToList(),
                                        mb, gpuSetup.MaxLength, chosenCooler.Part, request.Mode);
                                    if (brandCase != null && !MatchesBrand(chosenCase.Part, request.RequiredBrand))
                                    {
                                        chosenCase = brandCase;
                                        count++;
                                    }
                                }
                            }

                            if (count < request.RequiredBrandCount)
                            {
                                continue;
                            }
                        }

                        RigDesignResult candidate = new RigDesignResult
                        {
                            Success = true,
                            Case = ToChoice(RigSlotKind.Case, chosenCase, 1),
                            Motherboard = ToChoice(RigSlotKind.Motherboard, moboCand, 1),
                            Cpu = ToChoice(RigSlotKind.Cpu, cpuCand, 1),
                            Gpu = ToChoice(RigSlotKind.Gpu, gpuCand, gpuSetup.PrimaryQty),
                            Gpu2 = gpuSetup.Secondary != null ? ToChoice(RigSlotKind.Gpu, gpuSetup.Secondary, 1) : null,
                            Ram = ToChoice(RigSlotKind.Ram, chosenRam, ramQty),
                            Cooler = ToChoice(RigSlotKind.Cooler, chosenCooler, 1),
                            Psu = ToChoice(RigSlotKind.Psu, chosenPsu, 1),
                            Storage = ToChoice(RigSlotKind.Storage, chosenStorage, 1)
                        };

                        RecalculateMetrics(candidate, owned, includeStuffing: request.Mode == RigSolverMode.MaxPCBayProfit);

                        if (request.MaxBudget > 0 && candidate.InvoiceBudgetCost > request.MaxBudget)
                        {
                            continue;
                        }

                        double objective;
                        switch (request.Mode)
                        {
                            case RigSolverMode.MinCost:
                                objective = -candidate.OutOfPocketCost * 1000.0 - candidate.InvoiceBudgetCost * 1.0 + candidate.Total3DMark * 0.001;
                                break;
                            case RigSolverMode.MaxBudget:
                                objective = candidate.Total3DMark * 1000.0 - candidate.OutOfPocketCost * 0.1;
                                break;
                            case RigSolverMode.MaxPCBayProfit:
                                int usedOwnedCoreCount = candidate.AllCoreChoices().Count(c => c != null && c.IsOwned && c.IsUsed);
                                objective = candidate.EstimatedNetProfit * 1000.0 + usedOwnedCoreCount * 50.0 + candidate.Total3DMark * 0.01;
                                break;
                            default:
                                objective = -candidate.OutOfPocketCost;
                                break;
                        }

                        if (IsPreferredCase(candidate.Case?.Part, preferredCaseId) && (!hasAnyOwnedCase || (candidate.Case != null && candidate.Case.IsOwned)))
                        {
                            objective += 1e12;
                        }

                        if (objective > bestObjective)
                        {
                            bestObjective = objective;
                            bestResult = candidate;
                        }
                    }
                }
                }
            }
        }

        return bestResult;
    }

    public static void RecalculateMetrics(RigDesignResult result, Dictionary<string, int> ownedInventory = null, bool includeStuffing = false)
    {
        if (result == null) return;

        PartDescCPU cpu = result.Cpu?.Part as PartDescCPU;
        PartDescGPU gpu = result.Gpu?.Part as PartDescGPU;
        PartDescGPU gpu2 = result.Gpu2?.Part as PartDescGPU;
        PartDescRAM ram = result.Ram?.Part as PartDescRAM;
        PartDescPSU psu = result.Psu?.Part as PartDescPSU;

        int ramQty = result.Ram != null ? Math.Max(1, result.Ram.Quantity) : 1;
        int gpu1Qty = result.Gpu != null ? Math.Max(1, result.Gpu.Quantity) : 0;
        int gpu2Qty = result.Gpu2 != null ? Math.Max(1, result.Gpu2.Quantity) : 0;
        int totalGpus = Math.Min(2, gpu1Qty + gpu2Qty);

        int stockRamSpeed = GetStockRamSpeed(result.Motherboard?.Part, cpu, ram);
        result.CpuScore = CalculateCpuScore(cpu, ramQty, stockRamSpeed);
        if (gpu2 != null && gpu != null)
        {
            result.GpuScore = Math.Min(CalculateGpuScore(gpu, 2), CalculateGpuScore(gpu2, 2));
        }
        else
        {
            result.GpuScore = CalculateGpuScore(gpu, Math.Max(1, totalGpus));
        }
        result.Total3DMark = Combine3DMark(result.GpuScore, result.CpuScore);

        result.EstimatedWattage = (cpu != null ? cpu.m_wattage : 0)
            + (gpu != null ? gpu.m_wattage * gpu1Qty : 0)
            + (gpu2 != null ? gpu2.m_wattage * gpu2Qty : 0)
            + 60;
        result.PsuWattage = psu != null ? psu.m_wattage : 0;

        int cash = 0;
        int invoice = 0;
        int ownedCount = 0;
        int newCount = 0;
        int baseSellSum = 0;
        int looseOpp = 0;

        Dictionary<string, int> usedByCore = new();

        foreach (RigPartChoice choice in result.AllCoreChoices())
        {
            if (choice?.Part == null) continue;
            cash += choice.OutOfPocketCost;
            invoice += choice.BudgetValue;
            baseSellSum += choice.SellValue;
            if (choice.IsOwned)
            {
                ownedCount += choice.Quantity;
                looseOpp += choice.SellValue;
                usedByCore.TryGetValue(choice.Part.m_id, out int u);
                usedByCore[choice.Part.m_id] = u + choice.Quantity;
            }
            else
            {
                newCount += choice.Quantity;
            }
        }

        int noBonus = CareerConstants.s_benchmarkForNoBonus > 0 ? CareerConstants.s_benchmarkForNoBonus : 1000;
        int maxBonus = CareerConstants.s_benchmarkForMaxBonus > noBonus ? CareerConstants.s_benchmarkForMaxBonus : 10000;
        int maxPct = CareerConstants.s_maxBenchmarkBonusPercentage > 0 ? CareerConstants.s_maxBenchmarkBonusPercentage : 200;
        int bootBonus = CareerConstants.s_canBootResaleBonus > 0 ? CareerConstants.s_canBootResaleBonus : 100;

        float benchRatio = result.Total3DMark > noBonus
            ? Mathf.Min(1f, (float)(result.Total3DMark - noBonus) / (float)(maxBonus - noBonus))
            : 0f;
        float benchMult = 1f + benchRatio * maxPct / 100f;

        int days = CareerConstants.s_daysForAuction > 0 ? CareerConstants.s_daysForAuction : 5;
        result.ClosingDayOffset = days;

        float caseCatMarket = 100f;
        float caseMfrMarket = 100f;
        CareerStatus career = CareerStatus.Get();
        if (career != null && result.Case?.Part != null)
        {
            int closeDay = career.GetToday() + days;
            caseCatMarket = career.GetMarketValue(result.Case.Part.m_shopCategory.ToString(), closeDay);
            caseMfrMarket = career.GetMarketValue(result.Case.Part.m_manufacturer, closeDay);
        }

        result.CaseMarketPct = caseCatMarket;
        result.CaseMfrMarketPct = caseMfrMarket;
        result.CombinedMarketMultiplier = (caseCatMarket / 100f) * (caseMfrMarket / 100f);

        result.StuffedParts.Clear();
        if (includeStuffing && benchMult > 1.2f)
        {
            Dictionary<string, int> inv = ownedInventory ?? GetAvailableOwnedPartCounts();
            int remainingStorageSlots = 3;
            int remainingFanSlots = 4;

            List<KeyValuePair<PartDesc, int>> spares = new();
            foreach (KeyValuePair<string, int> kv in inv)
            {
                usedByCore.TryGetValue(kv.Key, out int used);
                int avail = kv.Value - used;
                if (avail <= 0) continue;

                PartDesc p = PartsDatabase.GetDesc(kv.Key);
                if (p == null || p.m_sellPrice <= 0) continue;
                if (p.m_type == PartDesc.Type.HDD || p.m_type == PartDesc.Type.SSD ||
                    p.m_type == PartDesc.Type.M2 || p.m_type == PartDesc.Type.CASE_FAN)
                {
                    spares.Add(new KeyValuePair<PartDesc, int>(p, avail));
                }
            }

            foreach (KeyValuePair<PartDesc, int> sp in spares.OrderByDescending(x => x.Key.m_sellPrice))
            {
                bool isFan = sp.Key.m_type == PartDesc.Type.CASE_FAN;
                int cap = isFan ? remainingFanSlots : remainingStorageSlots;
                if (cap <= 0) continue;

                int take = Math.Min(sp.Value, cap);
                if (isFan) remainingFanSlots -= take;
                else remainingStorageSlots -= take;

                int looseEst = sp.Key.m_sellPrice * take;
                int insideEst = (int)(looseEst * benchMult * result.CombinedMarketMultiplier * 0.94f);
                if (insideEst > looseEst)
                {
                    result.StuffedParts.Add(new StuffedPartRecommendation
                    {
                        Part = sp.Key,
                        Quantity = take,
                        LooseSaleEstimate = looseEst,
                        InsidePcEstimate = insideEst
                    });
                    baseSellSum += looseEst;
                    looseOpp += looseEst;
                }
            }
        }

        result.OutOfPocketCost = cash;
        result.InvoiceBudgetCost = invoice;
        result.OwnedPartCount = ownedCount;
        result.NewPartCount = newCount;
        result.BaseResaleSum = baseSellSum;

        int resaleWithBench = baseSellSum + (int)(baseSellSum * benchRatio * maxPct / 100f);
        result.ResaleValueWithBonus = resaleWithBench + bootBonus;

        int startPct = CareerConstants.s_auctionStartPercentage > 0 ? CareerConstants.s_auctionStartPercentage : 50;
        int maxBids = CareerConstants.s_maxBidsPerDay > 0 ? CareerConstants.s_maxBidsPerDay : 4;

        float startBid = result.ResaleValueWithBonus * startPct / 100f;
        float targetBid = result.ResaleValueWithBonus * result.CombinedMarketMultiplier;
        float finalDayLow = Mathf.Lerp(startBid, targetBid, 1f - 1f / days);

        float harmonicSum = 0f;
        for (int k = 1; k <= maxBids; k++)
        {
            harmonicSum += (float)k / (k + 1f);
        }
        float avgOrderFrac = harmonicSum / maxBids;

        result.MinFinalBid = (int)finalDayLow;
        result.MaxFinalBid = (int)targetBid;
        result.ExpectedFinalBid = (int)(finalDayLow + (targetBid - finalDayLow) * avgOrderFrac);
        result.LooseOpportunityCost = looseOpp;
        result.EstimatedNetProfit = result.ExpectedFinalBid - result.OutOfPocketCost - result.LooseOpportunityCost;
    }

    private static List<CandidatePart> GetCandidatesForSlot(
        RigSlotKind slot,
        RigDesignRequest request,
        Dictionary<string, int> ownedCounts,
        Func<List<CandidatePart>> buildAll)
    {
        if (request.PinnedSlots != null && request.PinnedSlots.TryGetValue(slot, out RigPartChoice pinned) && pinned?.Part != null)
        {
            int ownedQty = 0;
            if (pinned.IsOwned && ownedCounts != null)
            {
                ownedCounts.TryGetValue(pinned.Part.m_id, out ownedQty);
            }

            return new List<CandidatePart>
            {
                new CandidatePart
                {
                    Part = pinned.Part,
                    IsOwned = pinned.IsOwned,
                    IsUsed = pinned.IsUsed,
                    OwnedCount = Math.Max(pinned.Quantity, ownedQty),
                    EffectiveCost = pinned.IsOwned ? 0 : pinned.Part.m_price
                }
            };
        }

        return buildAll();
    }

    public static List<PickerCandidate> GetPickerCandidates(
        RigDesignResult current,
        RigSlotKind slot,
        bool compatibleOnly,
        OwnedPartsFilter ownedFilter = OwnedPartsFilter.PreferUsed,
        int? forJobId = null,
        Dictionary<string, int> softReserved = null)
    {
        Dictionary<string, int> owned = GetAvailableOwnedPartCounts(ownedFilter, forJobId, softReserved, out _, out Dictionary<string, int> ownedUsed);
        List<PickerCandidate> results = new();

        PartDesc mb = current?.Motherboard?.Part;
        PartDescCPU cpu = current?.Cpu?.Part as PartDescCPU;
        PartDescGPU gpu = current?.Gpu?.Part as PartDescGPU;
        PartDesc pcCase = current?.Case?.Part;
        PartDesc cooler = current?.Cooler?.Part;

        IEnumerable<CandidatePart> raw = slot switch
        {
            RigSlotKind.Case => BuildCandidates(PartDesc.Type.CASE, owned, useOwned: true, ownedUsed),
            RigSlotKind.Motherboard => BuildCandidates(PartDesc.Type.MOTHERBOARD, owned, useOwned: true, ownedUsed),
            RigSlotKind.Cpu => BuildCandidates(PartDesc.Type.CPU, owned, useOwned: true, ownedUsed),
            RigSlotKind.Gpu => BuildCandidates(PartDesc.Type.GPU, owned, useOwned: true, ownedUsed),
            RigSlotKind.Ram => BuildCandidates(PartDesc.Type.RAM, owned, useOwned: true, ownedUsed),
            RigSlotKind.Cooler => BuildCandidates(PartDesc.Type.AIR_COOLER, owned, useOwned: true, ownedUsed)
                .Concat(BuildCandidates(PartDesc.Type.LIQUID_COOLER, owned, useOwned: true, ownedUsed)),
            RigSlotKind.Psu => BuildCandidates(PartDesc.Type.PSU, owned, useOwned: true, ownedUsed),
            RigSlotKind.Storage => BuildCandidates(PartDesc.Type.HDD, owned, useOwned: true, ownedUsed)
                .Concat(BuildCandidates(PartDesc.Type.SSD, owned, useOwned: true, ownedUsed))
                .Concat(BuildCandidates(PartDesc.Type.M2, owned, useOwned: true, ownedUsed)),
            _ => Enumerable.Empty<CandidatePart>()
        };

        CareerStatus career = CareerStatus.Get();
        int closeDay = career != null
            ? career.GetToday() + (CareerConstants.s_daysForAuction > 0 ? CareerConstants.s_daysForAuction : 5)
            : 0;

        foreach (CandidatePart c in raw)
        {
            if (c?.Part == null) continue;
            bool compat = IsCompatibleWithCurrent(slot, c.Part, pcCase, mb, cpu, gpu, cooler);
            if (compatibleOnly && !compat)
            {
                continue;
            }

            results.Add(new PickerCandidate
            {
                Choice = ToChoice(slot, c, 1),
                IsCompatible = compat,
                StatSummary = FormatPartStatSummary(slot, c.Part, career, closeDay)
            });
        }

        return results
            .OrderByDescending(x => x.IsCompatible)
            .ThenByDescending(x => x.Choice.IsOwned)
            .ThenBy(x => x.Choice.OutOfPocketCost)
            .ThenBy(x => x.Choice.Part.m_price)
            .ToList();
    }

    public static List<PickerFacet> GetSlotFilterFacets(RigSlotKind slot, List<PickerCandidate> candidates)
    {
        List<PickerFacet> facets = new();
        if (candidates == null || candidates.Count == 0)
        {
            return facets;
        }

        List<PartDesc> parts = candidates
            .Where(c => c?.Choice?.Part != null)
            .Select(c => c.Choice.Part)
            .ToList();

        switch (slot)
        {
            case RigSlotKind.Cpu:
                AddFacet(facets, "Socket", "Socket",
                    parts.OfType<PartDescCPU>().Select(c => c.m_socket.ToString()),
                    (p, v) => p is PartDescCPU c && string.Equals(c.m_socket.ToString(), v, StringComparison.OrdinalIgnoreCase));
                AddFacet(facets, "OC", "OC",
                    new[] { "Unlocked" },
                    (p, v) => p is PartDescCPU c && c.m_canOverclock);
                break;

            case RigSlotKind.Motherboard:
                AddFacet(facets, "Socket", "Socket",
                    parts.Where(p => MoboType != null && MoboType.IsInstanceOfType(p)).Select(p => GetMoboSocket(p).ToString()),
                    (p, v) => MoboType != null && MoboType.IsInstanceOfType(p) && string.Equals(GetMoboSocket(p).ToString(), v, StringComparison.OrdinalIgnoreCase));
                AddFacet(facets, "Size", "Form",
                    parts.Where(p => MoboType != null && MoboType.IsInstanceOfType(p)).Select(p => GetMoboSize(p).ToString()),
                    (p, v) => MoboType != null && MoboType.IsInstanceOfType(p) && string.Equals(GetMoboSize(p).ToString(), v, StringComparison.OrdinalIgnoreCase));
                AddFacet(facets, "RAM", "RAM",
                    parts.Where(p => MoboType != null && MoboType.IsInstanceOfType(p)).Select(p => GetMoboRamType(p).ToString()),
                    (p, v) => MoboType != null && MoboType.IsInstanceOfType(p) && string.Equals(GetMoboRamType(p).ToString(), v, StringComparison.OrdinalIgnoreCase));
                AddFacet(facets, "MultiGPU", "Multi-GPU",
                    new[] { "SLI", "CrossFire" },
                    (p, v) => MoboType != null && MoboType.IsInstanceOfType(p) &&
                              ((v == "SLI" && GetMoboSupportsSli(p)) || (v == "CrossFire" && GetMoboSupportsCrossfire(p))));
                break;

            case RigSlotKind.Gpu:
                AddFacet(facets, "Chipset", "Chip",
                    parts.OfType<PartDescGPU>().Select(g => g.m_chipSetBrand).Where(s => !string.IsNullOrEmpty(s)),
                    (p, v) => p is PartDescGPU g && string.Equals(g.m_chipSetBrand, v, StringComparison.OrdinalIgnoreCase));
                AddFacet(facets, "MultiGPU", "Multi-GPU",
                    new[] { "SLI", "CrossFire", "Single" },
                    (p, v) => p is PartDescGPU g && (
                        (v == "SLI" && g.m_doubleGPU && g.m_useSLI) ||
                        (v == "CrossFire" && g.m_doubleGPU && !g.m_useSLI) ||
                        (v == "Single" && !g.m_doubleGPU)));
                AddFacet(facets, "VRAM", "VRAM",
                    parts.OfType<PartDescGPU>().Select(g => g.m_vramGb).Distinct().OrderBy(x => x).Select(x => $"{x}GB"),
                    (p, v) => p is PartDescGPU g && $"{g.m_vramGb}GB" == v,
                    preserveOrder: true);
                break;

            case RigSlotKind.Ram:
                AddFacet(facets, "DDR", "Type",
                    parts.OfType<PartDescRAM>().Select(r => r.m_ramType.ToString()),
                    (p, v) => p is PartDescRAM r && string.Equals(r.m_ramType.ToString(), v, StringComparison.OrdinalIgnoreCase));
                AddFacet(facets, "Size", "Size",
                    parts.OfType<PartDescRAM>().Select(r => r.m_sizeGb).Distinct().OrderBy(x => x).Select(x => $"{x}GB"),
                    (p, v) => p is PartDescRAM r && $"{r.m_sizeGb}GB" == v,
                    preserveOrder: true);
                AddFacet(facets, "Speed", "Freq",
                    parts.OfType<PartDescRAM>().Select(r => r.m_speedMhz).Distinct().OrderBy(x => x).Select(x => $"{x}"),
                    (p, v) => p is PartDescRAM r && r.m_speedMhz.ToString() == v,
                    preserveOrder: true);
                break;

            case RigSlotKind.Cooler:
                AddFacet(facets, "Type", "Type",
                    new[] { "Air", "AIO" },
                    (p, v) => (v == "Air" && p.m_type == PartDesc.Type.AIR_COOLER) ||
                              (v == "AIO" && p.m_type == PartDesc.Type.LIQUID_COOLER));
                AddFacet(facets, "Socket", "Socket",
                    parts.SelectMany(p => GetCoolerSockets(p) ?? Enumerable.Empty<CpuSocket>()).Select(s => s.ToString()),
                    (p, v) =>
                    {
                        List<CpuSocket> socks = GetCoolerSockets(p);
                        return socks == null || socks.Count == 0 || socks.Any(s => string.Equals(s.ToString(), v, StringComparison.OrdinalIgnoreCase));
                    });
                break;

            case RigSlotKind.Psu:
                AddFacet(facets, "Size", "Size",
                    parts.OfType<PartDescPSU>().Select(p => p.m_size.ToString()),
                    (p, v) => p is PartDescPSU psu && string.Equals(psu.m_size.ToString(), v, StringComparison.OrdinalIgnoreCase));
                AddFacet(facets, "Watts", "Watts",
                    new[] { "<500W", "500-699W", "700-999W", "1000W+" },
                    (p, v) => p is PartDescPSU psu && (
                        (v == "<500W" && psu.m_wattage < 500) ||
                        (v == "500-699W" && psu.m_wattage >= 500 && psu.m_wattage < 700) ||
                        (v == "700-999W" && psu.m_wattage >= 700 && psu.m_wattage < 1000) ||
                        (v == "1000W+" && psu.m_wattage >= 1000)),
                    preserveOrder: true);
                AddFacet(facets, "Mod", "Mod",
                    parts.OfType<PartDescPSU>().Select(p => p.m_modularity).Where(s => !string.IsNullOrEmpty(s)),
                    (p, v) => p is PartDescPSU psu && string.Equals(psu.m_modularity, v, StringComparison.OrdinalIgnoreCase));
                break;

            case RigSlotKind.Storage:
                AddFacet(facets, "Type", "Type",
                    new[] { "HDD", "SSD", "M.2" },
                    (p, v) => (v == "HDD" && p.m_type == PartDesc.Type.HDD) ||
                              (v == "SSD" && p.m_type == PartDesc.Type.SSD) ||
                              (v == "M.2" && p.m_type == PartDesc.Type.M2),
                    preserveOrder: true);
                AddFacet(facets, "Cap", "Size",
                    new[] { "<=256GB", "480-512GB", "1TB", "2TB+" },
                    (p, v) =>
                    {
                        int gb = StorageSizeGbField != null && StorageType != null && StorageType.IsInstanceOfType(p)
                            ? (int)StorageSizeGbField.GetValue(p)
                            : 0;
                        return (v == "<=256GB" && gb > 0 && gb <= 256) ||
                               (v == "480-512GB" && gb > 256 && gb <= 600) ||
                               (v == "1TB" && gb > 600 && gb <= 1200) ||
                               (v == "2TB+" && gb > 1200);
                    },
                    preserveOrder: true);
                break;

            case RigSlotKind.Case:
                AddFacet(facets, "FitsMobo", "Fits",
                    parts.SelectMany(p => GetCaseMoboTypes(p) ?? Enumerable.Empty<MotherboardType>()).Select(m => m.ToString()),
                    (p, v) =>
                    {
                        List<MotherboardType> mts = GetCaseMoboTypes(p);
                        return mts != null && mts.Any(m => string.Equals(m.ToString(), v, StringComparison.OrdinalIgnoreCase));
                    });
                break;
        }

        return facets;
    }

    private static void AddFacet(
        List<PickerFacet> facets,
        string key,
        string label,
        IEnumerable<string> rawValues,
        Func<PartDesc, string, bool> matcher,
        bool preserveOrder = false)
    {
        List<string> vals = preserveOrder
            ? rawValues.Where(v => !string.IsNullOrEmpty(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : rawValues.Where(v => !string.IsNullOrEmpty(v)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();
        if (vals.Count == 0) return;

        facets.Add(new PickerFacet
        {
            Key = key,
            Label = label,
            Values = vals,
            Matcher = matcher
        });
    }

    private static string FormatPartStatSummary(RigSlotKind slot, PartDesc part, CareerStatus career, int closeDay)
    {
        if (part == null) return "";
        switch (slot)
        {
            case RigSlotKind.Cpu when part is PartDescCPU cpu:
                int cScore = CalculateCpuScore(cpu, 1, cpu.m_defaultMemorySpeed);
                string oc = cpu.m_canOverclock ? " • OC" : "";
                return $"CPU {cScore} • {cpu.m_socket} • {cpu.m_wattage}W{oc}";
            case RigSlotKind.Gpu when part is PartDescGPU gpu:
                int gScore = CalculateGpuScore(gpu, 1);
                string mgpu = gpu.m_doubleGPU ? (gpu.m_useSLI ? " • SLI" : " • CF") : "";
                return $"GPU {gScore} • {gpu.m_vramGb}GB • {gpu.m_wattage}W{mgpu}";
            case RigSlotKind.Ram when part is PartDescRAM ram:
                return $"{ram.m_sizeGb}GB • {ram.m_speedMhz}MHz • {ram.m_ramType}";
            case RigSlotKind.Psu when part is PartDescPSU psu:
                return $"{psu.m_wattage}W • {psu.m_size} • {psu.m_modularity}";
            case RigSlotKind.Motherboard:
                string mMgpu = (GetMoboSupportsSli(part) ? " • SLI" : "") + (GetMoboSupportsCrossfire(part) ? " • CF" : "");
                return $"{GetMoboSocket(part)} • {GetMoboSize(part)} • {GetMoboRamType(part)}{mMgpu}";
            case RigSlotKind.Case:
                float mfr = career != null ? career.GetMarketValue(part.m_manufacturer, closeDay) : 100f;
                return $"{part.m_manufacturer} (D+5 Mkt {mfr:0}%)";
            case RigSlotKind.Storage:
                int sizeGb = StorageSizeGbField != null && StorageType != null && StorageType.IsInstanceOfType(part)
                    ? (int)StorageSizeGbField.GetValue(part)
                    : 0;
                return sizeGb > 0 ? $"{sizeGb}GB • {part.m_type}" : part.m_type.ToString();
            case RigSlotKind.Cooler:
                if (part.m_type == PartDesc.Type.LIQUID_COOLER)
                {
                    int rawSize = GetCoolerSize(part);
                    int fanMm = rawSize == 11 ? 140 : rawSize;
                    int radMm = fanMm * GetCoolerSlots(part);
                    return radMm > 0 ? $"AIO • {radMm}mm" : "AIO Liquid";
                }
                int h = GetCoolerHeight(part);
                return h > 0 ? $"Air • {h}mm" : "Air Cooler";
            default:
                return part.m_type.ToString();
        }
    }

    public static bool IsChoiceCompatibleWithRig(RigDesignResult current, RigSlotKind slot, RigPartChoice choice)
    {
        if (current == null || choice?.Part == null) return true;
        if (!IsCompatibleWithCurrent(
            slot,
            choice.Part,
            current.Case?.Part,
            current.Motherboard?.Part,
            current.Cpu?.Part as PartDescCPU,
            current.Gpu?.Part as PartDescGPU,
            current.Cooler?.Part))
        {
            return false;
        }

        if (current.IsDualGpu && current.Gpu?.Part is PartDescGPU gpu1)
        {
            if (slot == RigSlotKind.Motherboard)
            {
                if (gpu1.m_useSLI && !GetMoboSupportsSli(choice.Part)) return false;
                if (!gpu1.m_useSLI && !GetMoboSupportsCrossfire(choice.Part)) return false;
            }
            else if (slot == RigSlotKind.Case && current.Gpu2?.Part is PartDescGPU gpu2)
            {
                int maxGpu = GetCaseMaxGpuLength(choice.Part);
                if (maxGpu > 0 && gpu2.m_length > maxGpu) return false;
            }
            else if (slot == RigSlotKind.Psu && choice.Part is PartDescPSU psu)
            {
                int needed = current.EstimatedWattage + 40;
                if (psu.m_wattage < needed) return false;
            }
        }

        return true;
    }

    public static List<RigPartChoice> GetCompatibleAlternatives(RigDesignResult current, RigSlotKind slot, bool useOwned)
    {
        Dictionary<string, int> owned = GetAvailableOwnedPartCounts();
        List<RigPartChoice> results = new();

        PartDesc mb = current?.Motherboard?.Part;
        PartDescCPU cpu = current?.Cpu?.Part as PartDescCPU;
        PartDescGPU gpu = current?.Gpu?.Part as PartDescGPU;
        PartDesc pcCase = current?.Case?.Part;
        PartDesc cooler = current?.Cooler?.Part;

        IEnumerable<CandidatePart> raw = slot switch
        {
            RigSlotKind.Case => BuildCandidates(PartDesc.Type.CASE, owned, useOwned),
            RigSlotKind.Motherboard => BuildCandidates(PartDesc.Type.MOTHERBOARD, owned, useOwned),
            RigSlotKind.Cpu => BuildCandidates(PartDesc.Type.CPU, owned, useOwned),
            RigSlotKind.Gpu => BuildCandidates(PartDesc.Type.GPU, owned, useOwned),
            RigSlotKind.Ram => BuildCandidates(PartDesc.Type.RAM, owned, useOwned),
            RigSlotKind.Cooler => BuildCandidates(PartDesc.Type.AIR_COOLER, owned, useOwned)
                .Concat(BuildCandidates(PartDesc.Type.LIQUID_COOLER, owned, useOwned)),
            RigSlotKind.Psu => BuildCandidates(PartDesc.Type.PSU, owned, useOwned),
            RigSlotKind.Storage => BuildCandidates(PartDesc.Type.HDD, owned, useOwned)
                .Concat(BuildCandidates(PartDesc.Type.SSD, owned, useOwned))
                .Concat(BuildCandidates(PartDesc.Type.M2, owned, useOwned)),
            _ => Enumerable.Empty<CandidatePart>()
        };

        foreach (CandidatePart c in raw)
        {
            if (!IsCompatibleWithCurrent(slot, c.Part, pcCase, mb, cpu, gpu, cooler))
            {
                continue;
            }

            results.Add(ToChoice(slot, c, 1));
        }

        return results
            .OrderByDescending(x => x.IsOwned)
            .ThenBy(x => x.OutOfPocketCost)
            .ThenBy(x => x.Part.m_price)
            .ToList();
    }

    private static bool IsCompatibleWithCurrent(
        RigSlotKind slot,
        PartDesc part,
        PartDesc pcCase,
        PartDesc mb,
        PartDescCPU cpu,
        PartDescGPU gpu,
        PartDesc cooler)
    {
        switch (slot)
        {
            case RigSlotKind.Case:
                if (part == null || CaseType == null || !CaseType.IsInstanceOfType(part)) return false;
                if (mb != null)
                {
                    List<MotherboardType> moboTypes = GetCaseMoboTypes(part);
                    if (moboTypes != null && moboTypes.Count > 0 && !moboTypes.Contains(GetMoboSize(mb)))
                        return false;
                }
                if (gpu != null)
                {
                    int maxGpu = GetCaseMaxGpuLength(part);
                    if (maxGpu > 0 && gpu.m_length > maxGpu) return false;
                    if (PartDesc.s_waterCoolingTypes != null && PartDesc.s_waterCoolingTypes.Contains(gpu.m_type) &&
                        !CaseSupportsCustomWaterCooling(part))
                        return false;
                }
                if (cooler != null && !IsCoolerCompatibleWithCase(cooler, part))
                {
                    return false;
                }
                return true;

            case RigSlotKind.Motherboard:
                if (part == null || MoboType == null || !MoboType.IsInstanceOfType(part)) return false;
                if (cpu != null && GetMoboSocket(part) != cpu.m_socket) return false;
                if (pcCase != null)
                {
                    List<MotherboardType> moboTypes = GetCaseMoboTypes(pcCase);
                    if (moboTypes != null && moboTypes.Count > 0 && !moboTypes.Contains(GetMoboSize(part)))
                        return false;
                }
                return true;

            case RigSlotKind.Cpu:
                if (part is not PartDescCPU cp) return false;
                if (mb != null && cp.m_socket != GetMoboSocket(mb)) return false;
                return true;

            case RigSlotKind.Gpu:
                if (part is not PartDescGPU g) return false;
                if (pcCase != null)
                {
                    int maxGpu = GetCaseMaxGpuLength(pcCase);
                    if (maxGpu > 0 && g.m_length > maxGpu) return false;
                    if (PartDesc.s_waterCoolingTypes != null && PartDesc.s_waterCoolingTypes.Contains(g.m_type) &&
                        !CaseSupportsCustomWaterCooling(pcCase))
                        return false;
                }
                return true;

            case RigSlotKind.Ram:
                if (part is not PartDescRAM r) return false;
                if (mb != null && r.m_ramType != GetMoboRamType(mb)) return false;
                return true;

            case RigSlotKind.Cooler:
                if (part == null || CoolerType == null || !CoolerType.IsInstanceOfType(part)) return false;
                if (mb != null && !CoolerSupportsSocket(part, GetMoboSocket(mb))) return false;
                if (pcCase != null && !IsCoolerCompatibleWithCase(part, pcCase)) return false;
                return true;

            case RigSlotKind.Psu:
                if (part is not PartDescPSU p) return false;
                if (pcCase != null)
                {
                    int maxPsu = GetCaseMaxPsuLength(pcCase);
                    if (maxPsu > 0 && p.m_length > maxPsu) return false;
                    List<PSUSize> sizes = GetCasePsuSizes(pcCase);
                    if (sizes != null && sizes.Count > 0 && !sizes.Contains(p.m_size)) return false;
                }
                return true;

            default:
                return true;
        }
    }

    public static int AddMissingNewPartsToCart(RigDesignResult result, int? linkedJobId)
    {
        if (result == null)
        {
            return 0;
        }

        int addedCount = 0;
        int jobId = linkedJobId ?? 0;
        if (jobId > 0)
        {
            ShoppingListStore.ActiveTargetJobId = jobId;
        }

        Dictionary<string, PartDesc> partsById = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> neededById = new(StringComparer.OrdinalIgnoreCase);
        foreach (RigPartChoice choice in result.AllCoreChoices())
        {
            if (choice?.Part == null || choice.IsOwned)
            {
                continue;
            }

            partsById[choice.Part.m_id] = choice.Part;
            neededById.TryGetValue(choice.Part.m_id, out int cur);
            neededById[choice.Part.m_id] = cur + Math.Max(1, choice.Quantity);
        }

        foreach (KeyValuePair<string, int> kv in neededById)
        {
            PartDesc part = partsById[kv.Key];
            int alreadyForThisBuild = jobId != 0
                ? ShoppingListStore.GetPlannedNewQuantityForPart(jobId, kv.Key)
                : ShopAppPatches.GetPartCartQuantity(part);
            int toAdd = Math.Max(0, kv.Value - alreadyForThisBuild);
            if (toAdd <= 0)
            {
                continue;
            }

            if (ShopAppPatches.AddPartToCartForJob(jobId, part, toAdd))
            {
                addedCount += toAdd;
            }
        }

        if (addedCount > 0)
        {
            ShopAppPatches.RefreshAllShopBars();
            EmailAppPatches.RefreshAllOpenEmailUis();
        }

        return addedCount;
    }

    public static void GetMissingCartSummary(RigDesignResult result, int? linkedJobId, out int missingCount, out int missingCost)
    {
        missingCount = 0;
        missingCost = 0;
        if (result == null) return;

        int jobId = linkedJobId ?? 0;
        Dictionary<string, PartDesc> partsById = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> neededById = new(StringComparer.OrdinalIgnoreCase);
        foreach (RigPartChoice choice in result.AllCoreChoices())
        {
            if (choice?.Part == null || choice.IsOwned) continue;
            partsById[choice.Part.m_id] = choice.Part;
            neededById.TryGetValue(choice.Part.m_id, out int cur);
            neededById[choice.Part.m_id] = cur + Math.Max(1, choice.Quantity);
        }

        foreach (KeyValuePair<string, int> kv in neededById)
        {
            PartDesc part = partsById[kv.Key];
            int already = jobId != 0
                ? ShoppingListStore.GetPlannedNewQuantityForPart(jobId, kv.Key)
                : ShopAppPatches.GetPartCartQuantity(part);
            int need = Math.Max(0, kv.Value - already);
            missingCount += need;
            missingCost += need * part.m_price;
        }
    }

    private static RigPartChoice ToChoice(RigSlotKind slot, CandidatePart cand, int qty)
    {
        return new RigPartChoice
        {
            Slot = slot,
            Part = cand.Part,
            IsOwned = cand.IsOwned,
            IsUsed = cand.IsOwned && cand.IsUsed,
            Quantity = qty
        };
    }

    public static List<PickerCandidate> GetAllCaseCandidatesForConfig()
    {
        Dictionary<string, int> owned = GetAvailableOwnedPartCounts();
        CareerStatus career = CareerStatus.Get();
        List<PickerCandidate> results = new();
        IEnumerable<PartDesc> all = PartsDatabase.GetAllParts();
        if (all == null)
        {
            return results;
        }

        foreach (PartDesc p in all)
        {
            if (p == null || p.m_type != PartDesc.Type.CASE || p.IsOneTimePurchase() || p.m_price <= 0)
            {
                continue;
            }

            bool isOwned = owned.TryGetValue(p.m_id, out int cnt) && cnt > 0;
            bool inShop = career == null || career.IsAvailableInShop(p);

            results.Add(new PickerCandidate
            {
                Choice = new RigPartChoice
                {
                    Slot = RigSlotKind.Case,
                    Part = p,
                    IsOwned = isOwned,
                    Quantity = 1
                },
                IsCompatible = isOwned || inShop,
                StatSummary = FormatCaseBriefSummary(p, inShop, isOwned)
            });
        }

        return results
            .OrderByDescending(x => x.Choice.IsOwned)
            .ThenByDescending(x => x.IsCompatible)
            .ThenBy(x => x.Choice.Part.m_price)
            .ThenBy(x => x.Choice.Part.m_uiName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string FormatCaseDetails(PartDesc pcCase)
    {
        if (pcCase == null)
        {
            return "Auto (no preferred case — solver picks freely)";
        }

        List<MotherboardType> mobos = GetCaseMoboTypes(pcCase);
        string moboStr = mobos != null && mobos.Count > 0
            ? string.Join("/", mobos.Select(FormatMoboShort).ToArray())
            : "Unknown";
        int maxGpu = GetCaseMaxGpuLength(pcCase);
        int maxPsu = GetCaseMaxPsuLength(pcCase);
        int maxFan = GetCaseMaxCpuFanHeight(pcCase);
        int maxRad120 = GetCaseMaxRad120(pcCase);
        int maxRad140 = GetCaseMaxRad140(pcCase);
        string radStr = (maxRad120 <= 0 && maxRad140 <= 0)
            ? "None"
            : string.Join(" / ", new[]
            {
                maxRad120 > 0 ? $"{maxRad120 * 120}mm(120)" : null,
                maxRad140 > 0 ? $"{maxRad140 * 140}mm(140)" : null
            }.Where(s => s != null).ToArray());

        CareerStatus career = CareerStatus.Get();
        Dictionary<string, int> owned = GetAvailableOwnedPartCounts();
        bool isOwned = owned.TryGetValue(pcCase.m_id, out int cnt) && cnt > 0;
        bool inShop = career == null || career.IsAvailableInShop(pcCase);
        string avail = isOwned
            ? $"Owned ({cnt})" + (inShop ? " & In Shop" : "")
            : (inShop ? "Unlocked in Shop" : "Locked in Shop (fallback until unlocked)");

        return $"{pcCase.m_manufacturer} {pcCase.m_uiName}  (${pcCase.m_price})  •  {avail}\n" +
               $"Mobos: {moboStr}   •   GPU ≤ {maxGpu}mm   •   PSU ≤ {maxPsu}mm   •   Air ≤ {maxFan}mm   •   Rad: {radStr}";
    }

    private static string FormatCaseBriefSummary(PartDesc pcCase, bool inShop, bool isOwned)
    {
        List<MotherboardType> mobos = GetCaseMoboTypes(pcCase);
        string moboStr = mobos != null && mobos.Count > 0
            ? string.Join("/", mobos.Select(FormatMoboShort).ToArray())
            : "";
        string lockTag = (!isOwned && !inShop) ? " [LOCKED]" : "";
        return $"{moboStr} • GPU {GetCaseMaxGpuLength(pcCase)}mm{lockTag}";
    }

    private static string FormatMoboShort(MotherboardType mt)
    {
        return mt switch
        {
            MotherboardType.MINI_ITX => "ITX",
            MotherboardType.MICRO_ATX => "mATX",
            MotherboardType.S_ATX => "ATX",
            MotherboardType.E_ATX => "E-ATX",
            MotherboardType.XL_ATX => "XL-ATX",
            _ => mt.ToString()
        };
    }

    private static bool IsPreferredCase(PartDesc part, string preferredCaseId)
    {
        return !string.IsNullOrEmpty(preferredCaseId) &&
               part != null &&
               string.Equals(part.m_id, preferredCaseId, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesBrand(PartDesc part, string brand)
    {
        return part != null && !string.IsNullOrEmpty(brand) &&
               string.Equals(part.m_manufacturer, brand, StringComparison.OrdinalIgnoreCase);
    }

    private static int CountBrandMatches(
        string brand,
        CandidatePart pcCase,
        CandidatePart mobo,
        CandidatePart cpu,
        CandidatePart gpu,
        int gpuQty,
        CandidatePart gpu2,
        CandidatePart ram,
        int ramQty,
        CandidatePart cooler,
        CandidatePart psu,
        CandidatePart storage)
    {
        int total = 0;
        if (MatchesBrand(pcCase?.Part, brand)) total++;
        if (MatchesBrand(mobo?.Part, brand)) total++;
        if (MatchesBrand(cpu?.Part, brand)) total++;
        if (MatchesBrand(gpu?.Part, brand)) total += Math.Max(1, gpuQty);
        if (MatchesBrand(gpu2?.Part, brand)) total++;
        if (MatchesBrand(ram?.Part, brand)) total += ramQty;
        if (MatchesBrand(cooler?.Part, brand)) total++;
        if (MatchesBrand(psu?.Part, brand)) total++;
        if (MatchesBrand(storage?.Part, brand)) total++;
        return total;
    }

    private static void TrySwapSlotForBrand(
        ref CandidatePart current,
        List<CandidatePart> pool,
        string brand,
        RigSolverMode mode,
        ref int brandCount,
        int neededCount)
    {
        if (brandCount >= neededCount || current?.Part == null || MatchesBrand(current.Part, brand))
        {
            return;
        }

        CandidatePart bestBrand = pool
            .Where(c => MatchesBrand(c.Part, brand))
            .OrderBy(c => c.EffectiveCost)
            .ThenByDescending(c => c.IsOwned ? c.Part.m_sellPrice : 0)
            .FirstOrDefault();

        if (bestBrand != null)
        {
            current = bestBrand;
            brandCount++;
        }
    }

    private static List<CandidatePart> PruneCpus(List<CandidatePart> cpus, string requiredBrand = null)
    {
        List<CandidatePart> result = cpus.Where(c => c.IsOwned).ToList();
        var newOrdered = cpus
            .Where(c => !c.IsOwned && c.Part is PartDescCPU)
            .Select(c => new { Cand = c, Score = CalculateCpuScore((PartDescCPU)c.Part, 1, ((PartDescCPU)c.Part).m_defaultMemorySpeed) })
            .OrderBy(x => x.Cand.EffectiveCost)
            .ThenByDescending(x => x.Score);

        int bestScoreSoFar = -1;
        int bestBrandScoreSoFar = -1;
        foreach (var item in newOrdered)
        {
            bool keep = false;
            if (item.Score > bestScoreSoFar)
            {
                bestScoreSoFar = item.Score;
                keep = true;
            }
            if (!string.IsNullOrEmpty(requiredBrand) && MatchesBrand(item.Cand.Part, requiredBrand) && item.Score > bestBrandScoreSoFar)
            {
                bestBrandScoreSoFar = item.Score;
                keep = true;
            }
            if (keep && !result.Contains(item.Cand))
            {
                result.Add(item.Cand);
            }
        }

        return result;
    }

    private static List<CandidatePart> PruneGpus(List<CandidatePart> gpus, string requiredBrand = null, bool allowDualGpu = false)
    {
        List<CandidatePart> result = gpus.Where(g => g.IsOwned).ToList();
        var newOrdered = gpus
            .Where(g => !g.IsOwned && g.Part is PartDescGPU)
            .Select(g =>
            {
                PartDescGPU gp = (PartDescGPU)g.Part;
                return new
                {
                    Cand = g,
                    Gpu = gp,
                    Score = CalculateGpuScore(gp, 1),
                    DualScore = gp.m_doubleGPU ? CalculateGpuScore(gp, 2) : -1
                };
            })
            .OrderBy(x => x.Cand.EffectiveCost)
            .ThenByDescending(x => x.Score);

        int bestScoreSoFar = -1;
        int bestBrandScoreSoFar = -1;
        int bestCfDualSoFar = -1;
        int bestSliDualSoFar = -1;
        foreach (var item in newOrdered)
        {
            bool keep = false;
            if (item.Score > bestScoreSoFar)
            {
                bestScoreSoFar = item.Score;
                keep = true;
            }
            if (!string.IsNullOrEmpty(requiredBrand) && MatchesBrand(item.Cand.Part, requiredBrand) && item.Score > bestBrandScoreSoFar)
            {
                bestBrandScoreSoFar = item.Score;
                keep = true;
            }
            if (allowDualGpu && item.Gpu.m_doubleGPU)
            {
                if (!item.Gpu.m_useSLI && item.DualScore > bestCfDualSoFar)
                {
                    bestCfDualSoFar = item.DualScore;
                    keep = true;
                }
                else if (item.Gpu.m_useSLI && item.DualScore > bestSliDualSoFar)
                {
                    bestSliDualSoFar = item.DualScore;
                    keep = true;
                }
            }
            if (keep && !result.Contains(item.Cand))
            {
                result.Add(item.Cand);
            }
        }

        return result;
    }

    private static List<CandidatePart> PruneCases(
        List<CandidatePart> cases,
        RigSolverMode mode,
        string requiredBrand = null,
        string preferredCaseId = null,
        PartDesc requiredCooler = null,
        bool requireLiquidCoolerSupport = false)
    {
        List<CandidatePart> result = cases.Where(c => c.IsOwned).ToList();
        if (!string.IsNullOrEmpty(preferredCaseId))
        {
            foreach (CandidatePart c in cases.Where(c => IsPreferredCase(c.Part, preferredCaseId)))
            {
                if (!result.Contains(c)) result.Add(c);
            }
        }
        if (mode == RigSolverMode.MaxPCBayProfit)
        {
            CareerStatus career = CareerStatus.Get();
            int closeDay = career != null ? career.GetToday() + (CareerConstants.s_daysForAuction > 0 ? CareerConstants.s_daysForAuction : 5) : 0;

            var byMarket = cases
                .Where(c => !c.IsOwned)
                .OrderByDescending(c => career != null ? career.GetMarketValue(c.Part.m_manufacturer, closeDay) : 100f)
                .ThenBy(c => c.EffectiveCost)
                .Take(12);
            var cheapest = cases.Where(c => !c.IsOwned).OrderBy(c => c.EffectiveCost).Take(6);
            foreach (CandidatePart c in byMarket.Concat(cheapest))
            {
                if (!result.Contains(c)) result.Add(c);
            }
        }
        else
        {
            result.AddRange(cases.Where(c => !c.IsOwned).OrderBy(c => c.EffectiveCost).Take(10));
        }

        if (requiredCooler != null)
        {
            foreach (CandidatePart c in cases.Where(c => !c.IsOwned && IsCoolerCompatibleWithCase(requiredCooler, c.Part)).OrderBy(c => c.EffectiveCost).Take(6))
            {
                if (!result.Contains(c)) result.Add(c);
            }
        }
        else if (requireLiquidCoolerSupport)
        {
            foreach (CandidatePart c in cases.Where(c => !c.IsOwned && (GetCaseMaxRad120(c.Part) > 0 || GetCaseMaxRad140(c.Part) > 0)).OrderBy(c => c.EffectiveCost).Take(6))
            {
                if (!result.Contains(c)) result.Add(c);
            }
        }

        if (!string.IsNullOrEmpty(requiredBrand))
        {
            foreach (CandidatePart c in cases.Where(c => !c.IsOwned && MatchesBrand(c.Part, requiredBrand)).OrderBy(c => c.EffectiveCost).Take(4))
            {
                if (!result.Contains(c)) result.Add(c);
            }
        }

        return result;
    }

    private static CandidatePart PickBestMobo(List<CandidatePart> compatMobos, RigSolverMode mode)
    {
        if (mode == RigSolverMode.MaxPCBayProfit)
        {
            CandidatePart bestOwned = compatMobos.Where(m => m.IsOwned).OrderByDescending(m => m.Part.m_sellPrice).FirstOrDefault();
            if (bestOwned != null) return bestOwned;
        }
        else
        {
            CandidatePart owned = compatMobos.Where(m => m.IsOwned).OrderBy(m => m.Part.m_sellPrice).FirstOrDefault();
            if (owned != null) return owned;
        }

        return compatMobos.OrderBy(m => m.EffectiveCost).FirstOrDefault();
    }

    private static void UpgradeSupportingPartsWithinBudget(
        RigDesignResult result,
        RigDesignRequest request,
        List<CandidatePart> coolers,
        List<CandidatePart> storages,
        List<CandidatePart> psus,
        List<CandidatePart> mobos,
        List<CandidatePart> cases,
        Dictionary<string, int> owned,
        string preferredCaseId = null)
    {
        bool unlimited = request.MaxBudget <= 0;
        int maxBudget = request.MaxBudget;

        bool PreservesBrandRequirement(RigSlotKind slot, PartDesc newPart)
        {
            if (string.IsNullOrEmpty(request.RequiredBrand) || request.RequiredBrandCount <= 0)
            {
                return true;
            }
            int matches = 0;
            foreach (RigPartChoice ch in result.AllCoreChoices())
            {
                PartDesc p = ch.Slot == slot ? newPart : ch.Part;
                if (MatchesBrand(p, request.RequiredBrand))
                {
                    matches += ch.Quantity;
                }
            }
            return matches >= request.RequiredBrandCount;
        }

        void TryUpgradeSlot(RigSlotKind slot, IEnumerable<CandidatePart> candidates, Func<CandidatePart, float> qualityKey)
        {
            if (request.PinnedSlots != null && request.PinnedSlots.ContainsKey(slot))
            {
                return;
            }

            RigPartChoice current = result.GetSlot(slot);
            if (current == null) return;

            int currentBudgetVal = current.BudgetValue;
            int remaining = unlimited ? int.MaxValue : (maxBudget - result.InvoiceBudgetCost + currentBudgetVal);

            CandidatePart best = candidates
                .Where(c => c?.Part != null
                    && IsChoiceCompatibleWithRig(result, slot, ToChoice(slot, c, 1))
                    && PreservesBrandRequirement(slot, c.Part)
                    && ToChoice(slot, c, 1).BudgetValue <= remaining)
                .OrderByDescending(qualityKey)
                .FirstOrDefault();

            if (best != null && qualityKey(best) > qualityKey(new CandidatePart { Part = current.Part, IsOwned = current.IsOwned }))
            {
                result.SetSlot(slot, ToChoice(slot, best, 1));
                RecalculateMetrics(result, owned, includeStuffing: false);
            }
        }

        // Order of upgrade value: Cooler (prevent throttling) -> Storage (SSD/M.2 size) -> PSU -> Motherboard -> Case
        TryUpgradeSlot(RigSlotKind.Cooler, coolers, c => c.Part.m_price);
        TryUpgradeSlot(RigSlotKind.Storage, storages, c => GetStorageSizeGb(c.Part) * 0.1f + c.Part.m_price);
        TryUpgradeSlot(RigSlotKind.Psu, psus, c => (c.Part is PartDescPSU p ? p.m_wattage : 0) * 0.2f + c.Part.m_price);
        TryUpgradeSlot(RigSlotKind.Motherboard, mobos, c => c.Part.m_price);
        if (!IsPreferredCase(result.Case?.Part, preferredCaseId))
        {
            TryUpgradeSlot(RigSlotKind.Case, cases, c => c.Part.m_price);
        }
    }

    private static CandidatePart PickBestRam(List<CandidatePart> rams, RAMType ramType, RigSolverMode mode, int minRamGb, int minRamSticks, int cpuMaxChannels, out int quantity)
    {
        quantity = 1;
        var compat = rams.Where(r => r.Part is PartDescRAM pr && pr.m_ramType == ramType).ToList();
        if (compat.Count == 0) return null;

        int requiredSticksFloor = Math.Max(1, minRamSticks);

        if (mode == RigSolverMode.MaxBudget)
        {
            // Maximize RAM speed and memory channels (directly boosts CPU 3DMark!) while meeting minRamGb
            int targetChannels = Math.Max(1, Math.Min(cpuMaxChannels > 0 ? cpuMaxChannels : 2, 2));
            CandidatePart best = null;
            int bestQty = 1;
            int bestSpeed = -1;
            int bestSize = -1;

            foreach (CandidatePart c in compat)
            {
                PartDescRAM pr = (PartDescRAM)c.Part;
                if (pr.m_sizeGb <= 0) continue;
                int minSticks = Math.Max(requiredSticksFloor, minRamGb > 0 ? (minRamGb + pr.m_sizeGb - 1) / pr.m_sizeGb : 1);
                int desiredSticks = Math.Max(minSticks, targetChannels);
                int maxSticks = c.IsOwned ? Math.Min(c.OwnedCount, 4) : 4;
                if (minSticks > maxSticks) continue;
                int sticks = Math.Min(desiredSticks, maxSticks);

                int totalGb = pr.m_sizeGb * sticks;
                if (pr.m_speedMhz > bestSpeed || (pr.m_speedMhz == bestSpeed && totalGb > bestSize))
                {
                    best = c;
                    bestQty = sticks;
                    bestSpeed = pr.m_speedMhz;
                    bestSize = totalGb;
                }
            }

            if (best != null)
            {
                quantity = bestQty;
                return best;
            }
        }

        if (minRamGb > 0 || minRamSticks > 1)
        {
            // Find candidates that can satisfy minRamGb and minRamSticks within up to 4 sticks (or OwnedCount for owned sticks)
            CandidatePart best = null;
            int bestQty = 1;
            int bestCost = int.MaxValue;
            int bestSell = -1;

            foreach (CandidatePart c in compat)
            {
                PartDescRAM pr = (PartDescRAM)c.Part;
                if (pr.m_sizeGb <= 0) continue;
                int neededSticks = Math.Max(requiredSticksFloor, minRamGb > 0 ? (minRamGb + pr.m_sizeGb - 1) / pr.m_sizeGb : 1);
                int maxSticks = c.IsOwned ? Math.Min(c.OwnedCount, 4) : 4;
                if (neededSticks > maxSticks) continue;

                int totalCost = c.EffectiveCost * neededSticks;
                int totalSell = c.Part.m_sellPrice * neededSticks;
                bool isBetter = best == null
                    || totalCost < bestCost
                    || (totalCost == bestCost && (mode == RigSolverMode.MaxPCBayProfit ? totalSell > bestSell : totalSell < bestSell));
                if (isBetter)
                {
                    best = c;
                    bestQty = neededSticks;
                    bestCost = totalCost;
                    bestSell = totalSell;
                }
            }

            quantity = bestQty;
            return best;
        }

        if (mode == RigSolverMode.MaxPCBayProfit)
        {
            CandidatePart bestOwned = compat.Where(r => r.IsOwned).OrderByDescending(r => r.Part.m_sellPrice).FirstOrDefault();
            if (bestOwned != null) return bestOwned;
        }
        else if (mode == RigSolverMode.MaxBudget)
        {
            CandidatePart owned = compat.Where(r => r.IsOwned).OrderByDescending(r => ((PartDescRAM)r.Part).m_speedMhz).FirstOrDefault();
            if (owned != null) return owned;
        }
        else
        {
            CandidatePart owned = compat.Where(r => r.IsOwned).OrderBy(r => r.Part.m_sellPrice).FirstOrDefault();
            if (owned != null) return owned;
        }

        return compat.OrderBy(r => r.EffectiveCost).ThenByDescending(r => ((PartDescRAM)r.Part).m_speedMhz).FirstOrDefault();
    }

    private static CandidatePart PickBestCooler(List<CandidatePart> coolers, CpuSocket socket, RigSolverMode mode, PartDesc requiredCase = null)
    {
        var compat = coolers.Where(c =>
            c.Part != null &&
            CoolerType != null &&
            CoolerType.IsInstanceOfType(c.Part) &&
            CoolerSupportsSocket(c.Part, socket) &&
            (requiredCase == null || IsCoolerCompatibleWithCase(c.Part, requiredCase)));
        if (mode == RigSolverMode.MaxPCBayProfit)
        {
            CandidatePart bestOwned = compat.Where(c => c.IsOwned).OrderByDescending(c => c.Part.m_sellPrice).FirstOrDefault();
            if (bestOwned != null) return bestOwned;
        }
        else
        {
            CandidatePart owned = compat.Where(c => c.IsOwned).OrderBy(c => c.Part.m_sellPrice).FirstOrDefault();
            if (owned != null) return owned;
        }

        return compat.OrderBy(c => c.EffectiveCost).FirstOrDefault();
    }

    private static CandidatePart PickBestCase(
        List<CandidatePart> cases,
        PartDesc mb,
        int maxGpuLengthNeeded,
        PartDesc cooler,
        RigSolverMode mode,
        string preferredCaseId = null)
    {
        MotherboardType mbSize = GetMoboSize(mb);

        List<CandidatePart> compat = cases.Where(c =>
        {
            if (c.Part == null || CaseType == null || !CaseType.IsInstanceOfType(c.Part)) return false;
            List<MotherboardType> moboTypes = GetCaseMoboTypes(c.Part);
            if (moboTypes != null && moboTypes.Count > 0 && !moboTypes.Contains(mbSize))
                return false;
            int maxGpu = GetCaseMaxGpuLength(c.Part);
            if (maxGpu > 0 && maxGpuLengthNeeded > maxGpu)
                return false;
            if (cooler != null && !IsCoolerCompatibleWithCase(cooler, c.Part))
                return false;
            return true;
        }).ToList();

        if (!string.IsNullOrEmpty(preferredCaseId))
        {
            CandidatePart prefOwned = compat.FirstOrDefault(c => c.IsOwned && IsPreferredCase(c.Part, preferredCaseId));
            if (prefOwned != null) return prefOwned;
        }

        // Prefer any existing owned case (inventory, cupboard, or hallway) before buying a new case
        List<CandidatePart> ownedCompat = compat.Where(c => c.IsOwned).ToList();
        if (ownedCompat.Count > 0)
        {
            if (mode == RigSolverMode.MaxPCBayProfit)
            {
                CareerStatus career = CareerStatus.Get();
                int closeDay = career != null ? career.GetToday() + (CareerConstants.s_daysForAuction > 0 ? CareerConstants.s_daysForAuction : 5) : 0;
                return ownedCompat
                    .OrderByDescending(c =>
                    {
                        float mfr = career != null ? career.GetMarketValue(c.Part.m_manufacturer, closeDay) : 100f;
                        return mfr * 10f + c.Part.m_sellPrice * 0.2f;
                    })
                    .FirstOrDefault();
            }

            return ownedCompat.OrderBy(c => c.Part.m_sellPrice).FirstOrDefault();
        }

        if (!string.IsNullOrEmpty(preferredCaseId))
        {
            CandidatePart prefNew = compat.FirstOrDefault(c => !c.IsOwned && IsPreferredCase(c.Part, preferredCaseId));
            if (prefNew != null) return prefNew;
        }

        if (mode == RigSolverMode.MaxPCBayProfit)
        {
            CareerStatus career = CareerStatus.Get();
            int closeDay = career != null ? career.GetToday() + (CareerConstants.s_daysForAuction > 0 ? CareerConstants.s_daysForAuction : 5) : 0;
            return compat
                .OrderByDescending(c =>
                {
                    float mfr = career != null ? career.GetMarketValue(c.Part.m_manufacturer, closeDay) : 100f;
                    return mfr * 10f - c.EffectiveCost * 0.05f;
                })
                .FirstOrDefault();
        }

        return compat.OrderBy(c => c.EffectiveCost).FirstOrDefault();
    }

    private static CandidatePart PickBestPsu(List<CandidatePart> psus, PartDesc pcCase, int neededWatts, RigSolverMode mode)
    {
        int maxPsuLen = GetCaseMaxPsuLength(pcCase);
        List<PSUSize> psuSizes = GetCasePsuSizes(pcCase);

        var compat = psus.Where(p =>
        {
            if (p.Part is not PartDescPSU psu) return false;
            if (psu.m_wattage < neededWatts) return false;
            if (maxPsuLen > 0 && psu.m_length > maxPsuLen) return false;
            if (psuSizes != null && psuSizes.Count > 0 && !psuSizes.Contains(psu.m_size)) return false;
            return true;
        });

        if (mode == RigSolverMode.MaxPCBayProfit)
        {
            CandidatePart bestOwned = compat.Where(p => p.IsOwned).OrderByDescending(p => p.Part.m_sellPrice).FirstOrDefault();
            if (bestOwned != null) return bestOwned;
        }
        else
        {
            CandidatePart owned = compat.Where(p => p.IsOwned).OrderBy(p => p.Part.m_sellPrice).FirstOrDefault();
            if (owned != null) return owned;
        }

        return compat.OrderBy(p => p.EffectiveCost).FirstOrDefault();
    }
}
