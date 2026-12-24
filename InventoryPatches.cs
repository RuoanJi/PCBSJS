using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PCBSJS;

internal static class InventoryPatches
{
    private static readonly FieldInfo ItemsPendingField = AccessTools.Field(typeof(Inventory), "m_itemsPendingCreation");
    private static readonly FieldInfo ForCaseField = AccessTools.Field(typeof(Inventory), "m_forCase");
    private static readonly FieldInfo TooltipField = AccessTools.Field(typeof(ItemDisplay), "m_tooltip");

    private static Dictionary<PartInstance, ShoppingListStore.InventoryReservation> _currentReservations = new();
    private static int _currentInventoryJobId;
    private static readonly Dictionary<Inventory, GameObject> BuildSwitcherBars = new();

    private static readonly Color OriginalPartBannerColor = new(0.10f, 0.56f, 0.62f, 0.96f);
    private static readonly Color CurrentJobBannerColor = new(0.14f, 0.58f, 0.24f, 0.96f);
    private static readonly Color OtherJobBannerColor = new(0.80f, 0.45f, 0.08f, 0.96f);
    private static readonly Color BrowseJobBannerColor = new(0.14f, 0.46f, 0.76f, 0.96f);
    private static readonly Color SwitcherBarBg = new(0.09f, 0.12f, 0.17f, 0.95f);
    private static readonly Color SwitcherInactiveBtn = new(0.24f, 0.29f, 0.37f, 0.96f);

    public static void Cleanup()
    {
        _currentReservations.Clear();
        _currentInventoryJobId = 0;
        foreach (GameObject bar in BuildSwitcherBars.Values)
        {
            if (bar != null)
            {
                Object.Destroy(bar);
            }
        }
        BuildSwitcherBars.Clear();
    }

    private static void UpdateBenchBuildSwitcher(Inventory inv, ComputerSave currentComputer)
    {
        if (inv == null)
        {
            return;
        }

        if (BuildSwitcherBars.TryGetValue(inv, out GameObject existing) && existing != null)
        {
            Object.Destroy(existing);
        }
        BuildSwitcherBars.Remove(inv);

        if (currentComputer == null)
        {
            return;
        }

        List<ShoppingListStore.ActiveBuildOption> options = ShoppingListStore.GetActiveBenchBuildOptions(currentComputer);
        if (options.Count == 0 || (options.Count == 1 && !ShoppingListStore.IsRigBuildId(options[0].BuildId)))
        {
            return;
        }

        int focusedId = ShoppingListStore.ResolveEffectiveFreeBuildFocusId(currentComputer);
        Transform parent = inv.inventory != null ? inv.inventory.transform : inv.transform;
        Font font = UiHelper.GetFont(parent);

        GameObject bar = UiHelper.CreateUIObject("PCBSJS_ActiveBuildBar", parent, trackForCleanup: false);
        UiHelper.AddImage(bar, SwitcherBarBg);
        RectTransform rt = bar.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.5f, 1f);
        rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -6f);
        rt.sizeDelta = new Vector2(0f, 28f);

        HorizontalLayoutGroup hlg = bar.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(8, 8, 3, 3);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;

        ContentSizeFitter csf = bar.AddComponent<ContentSizeFitter>();
        csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        csf.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

        Text lbl = UiHelper.CreateText("Lbl", bar.transform, "Assembling:", 12, new Color(0.78f, 0.84f, 0.92f, 1f),
            TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
        lbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 78f;

        foreach (ShoppingListStore.ActiveBuildOption opt in options)
        {
            bool isFocused = opt.BuildId == focusedId;
            string prefix = isFocused ? "★ " : "";
            string countTag = opt.RemainingCount == 0 ? "✓" : $"{opt.RemainingCount}/{opt.TotalCount}";
            string btnText = $"{prefix}{opt.Label} ({countTag})";
            int capturedId = opt.BuildId;
            ComputerSave capturedComp = currentComputer;

            Button btn = UiHelper.CreateButton("BuildFocus_" + capturedId, bar.transform, btnText,
                isFocused ? CurrentJobBannerColor : (opt.IsBoundToOtherPc ? OtherJobBannerColor : SwitcherInactiveBtn), Color.white, 11, () =>
                {
                    ShoppingListStore.BindComputerToBuild(capturedComp, capturedId);
                    ShoppingListStore.ActiveBuildFocusId = capturedId;
                    inv.ConstructInventory(false);
                }, font, track: false);
            LayoutElement btnLe = btn.gameObject.AddComponent<LayoutElement>();
            btnLe.preferredWidth = Mathf.Clamp(btnText.Length * 7.2f + 14f, 88f, 175f);
            btnLe.preferredHeight = 22f;
        }

        if (ShoppingListStore.IsRigBuildId(focusedId))
        {
            int doneId = focusedId;
            Button doneBtn = UiHelper.CreateButton("BuildDone_" + doneId, bar.transform, "Done ✓",
                new Color(0.18f, 0.45f, 0.68f, 0.96f), Color.white, 11, () =>
                {
                    ShoppingListStore.ClearRigBuildReservations(doneId);
                    inv.ConstructInventory(false);
                }, font, track: false);
            LayoutElement doneLe = doneBtn.gameObject.AddComponent<LayoutElement>();
            doneLe.preferredWidth = 58f;
            doneLe.preferredHeight = 22f;
        }

        bar.transform.SetAsLastSibling();
        BuildSwitcherBars[inv] = bar;
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.ConstructInventory))]
    private static class InventoryConstructPatch
    {
        private static void Postfix(Inventory __instance)
        {
            if (__instance == null)
            {
                return;
            }

            Case forCase = ForCaseField?.GetValue(__instance) as Case;
            bool hasCase = forCase != null;
            int currentJobId = hasCase && forCase.m_computer != null && forCase.m_computer.m_status != null
                ? forCase.m_computer.m_status.jobID
                : 0;
            _currentInventoryJobId = currentJobId;

            UpdateBenchBuildSwitcher(__instance, hasCase && currentJobId == 0 ? forCase.m_computer : null);

            if (ItemsPendingField?.GetValue(__instance) is not List<PartInstance> pending || pending.Count == 0)
            {
                _currentReservations.Clear();
                return;
            }

            _currentReservations = ShoppingListStore.BuildInventoryReservations(currentJobId, pending, forCase?.m_computer);

            bool hasCurrentJobParts = currentJobId != 0 && pending.Any(pi => pi != null && pi.GetJobId() == currentJobId);
            bool hasOtherJobParts = hasCase && pending.Any(pi => pi != null && pi.GetJobId() != 0 && pi.GetJobId() != currentJobId);
            if (_currentReservations.Count == 0 && !hasCurrentJobParts && !hasOtherJobParts)
            {
                return;
            }

            // Stable priority sort:
            // 0 = customer's locked parts for this job (must be re-installed)
            // 1 = shopping list / rig build parts reserved for this job/build (floated to top!)
            // 2 = customer's original unlocked parts for this job ($0 budget to re-install)
            // 3 = unreserved parts (preserves existing F1-F4 sort order)
            // 4 = parts locked to, original from, or reserved for OTHER active jobs (pushed below unreserved)
            List<PartInstance> sorted = pending
                .Select((pi, idx) => new { Part = pi, Index = idx, Priority = GetPriority(pi, currentJobId, hasCase) })
                .OrderBy(x => x.Priority)
                .ThenBy(x => x.Index)
                .Select(x => x.Part)
                .ToList();

            pending.Clear();
            pending.AddRange(sorted);
        }

        private static int GetPriority(PartInstance pi, int currentJobId, bool hasCase)
        {
            if (pi == null) return 3;
            int partJobId = pi.GetJobId();
            if (currentJobId != 0 && partJobId == currentJobId) return 0;
            if (hasCase && partJobId != 0 && partJobId != currentJobId) return 4;

            if (_currentReservations.TryGetValue(pi, out ShoppingListStore.InventoryReservation res))
            {
                if (res.IsForCurrentJob) return res.IsOriginalPart ? 2 : 1;
                return hasCase ? 4 : (res.IsOriginalPart ? 2 : 1);
            }

            return 3;
        }
    }

    [HarmonyPatch(typeof(ItemDisplay), nameof(ItemDisplay.Init))]
    private static class ItemDisplayInitPatch
    {
        private static void Postfix(ItemDisplay __instance, PartInstance item, Case forCase)
        {
            if (__instance == null || item == null)
            {
                return;
            }

            if (!_currentReservations.TryGetValue(item, out ShoppingListStore.InventoryReservation res))
            {
                return;
            }

            bool workingOnBenchPc = forCase != null;
            bool workingOnJobPc = (forCase?.m_computer?.m_status?.jobID ?? 0) != 0;

            Color bgColor;
            string badgeLabel;
            string tooltipNote;

            if (res.IsOriginalPart)
            {
                if (res.IsForCurrentJob)
                {
                    bgColor = OriginalPartBannerColor;
                    badgeLabel = "★ ORIGINAL PART";
                    tooltipNote = $"Original unlocked part from this job ({res.JobLabel}) — $0 budget to reinstall";
                }
                else if (workingOnBenchPc)
                {
                    bgColor = OtherJobBannerColor;
                    badgeLabel = $"ORIG {res.JobLabel}";
                    tooltipNote = $"Original unlocked part from another active job ({res.JobLabel})";
                }
                else
                {
                    bgColor = BrowseJobBannerColor;
                    badgeLabel = $"ORIG {res.JobLabel}";
                    tooltipNote = $"Original unlocked part from {res.JobLabel}";
                }
            }
            else if (res.IsForCurrentJob)
            {
                bgColor = CurrentJobBannerColor;
                bool isRigBuild = ShoppingListStore.IsRigBuildId(res.JobId);
                badgeLabel = isRigBuild
                    ? $"★ FOR {res.JobLabel}"
                    : (workingOnJobPc ? "★ FOR THIS JOB" : $"★ FOR {res.JobLabel}");
                tooltipNote = isRigBuild
                    ? "Tagged in Rig Designer for this PC build"
                    : $"On shopping list for this build ({res.JobLabel})";
            }
            else if (workingOnBenchPc)
            {
                bgColor = OtherJobBannerColor;
                badgeLabel = $"FOR {res.JobLabel}";
                tooltipNote = $"Reserved on shopping list for another build ({res.JobLabel})";
            }
            else
            {
                bgColor = BrowseJobBannerColor;
                badgeLabel = $"FOR {res.JobLabel}";
                tooltipNote = $"On shopping list for {res.JobLabel}";
            }

            GameObject banner = UiHelper.CreateUIObject("PCBSJS_ReservationBadge", __instance.transform);
            UiHelper.AddImage(banner, bgColor);

            RectTransform rt = banner.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(0f, 20f);
            rt.anchoredPosition = Vector2.zero;

            Font font = UiHelper.GetFont(__instance.transform);
            Text txt = UiHelper.CreateText("Label", banner.transform, badgeLabel, 11, Color.white,
                TextAnchor.MiddleCenter, FontStyle.Bold, font, track: false);
            txt.rectTransform.anchorMin = Vector2.zero;
            txt.rectTransform.anchorMax = Vector2.one;
            txt.rectTransform.offsetMin = new Vector2(4f, 0f);
            txt.rectTransform.offsetMax = new Vector2(-4f, 0f);

            banner.transform.SetAsLastSibling();

            // Append note to tooltip
            if (TooltipField != null)
            {
                string existing = TooltipField.GetValue(__instance) as string ?? string.Empty;
                string updated = string.IsNullOrEmpty(existing) ? tooltipNote : existing + "\n" + tooltipNote;
                TooltipField.SetValue(__instance, updated);
            }
        }
    }
}
