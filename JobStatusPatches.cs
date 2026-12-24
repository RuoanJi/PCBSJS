using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PCBSJS;

internal static class JobStatusPatches
{
    private struct HiddenRequirementEntry
    {
        public string Text;
        public bool Complete;
        public bool IsOptionalHidden;
    }

    private sealed class StatusRowUi
    {
        public GameObject Root;
        public RectTransform Rect;
        public Image SquareIcon;
        public Text Label;
    }

    private sealed class AdjustedRect
    {
        public RectTransform Rect;
        public float OriginalOffsetMinY;
    }

    private sealed class FooterPanelUi
    {
        public GameObject Root;
        public RectTransform RootRect;
        public LayoutElement LayoutElement;
        public bool UsesVerticalLayout;
        public Font Font;
        public int FontSize;
        public float IconSize;
        public float RowHeight;
        public float PaddingY;
        public float RowGap;
        public float LeftInset;
        public float RightInset;
        public float IconTextGap;
        public float DividerHeight;
        public float HeaderHeight;
        public float SectionGap;
        public StatusRowUi CablesRow;
        public StatusRowUi CasePartsRow;
        public GameObject HiddenDivider;
        public RectTransform HiddenDividerRect;
        public GameObject HiddenHeader;
        public RectTransform HiddenHeaderRect;
        public readonly List<StatusRowUi> HiddenRows = new();
        public readonly List<AdjustedRect> AdjustedRects = new();
    }

    private sealed class JobStatusUiState
    {
        public FooterPanelUi JobFooter;
        public FooterPanelUi NonJobFooter;
    }

    private static readonly Dictionary<JobStatus, JobStatusUiState> States = new();

    private static readonly Color CompleteColor = new(0.22f, 0.69f, 0.38f, 1f);
    private static readonly Color IncompleteColor = new(1f, 0f, 0f, 1f);
    private static readonly Color OptionalIncompleteColor = new(0.86f, 0.42f, 0.05f, 1f);
    private static readonly Color HiddenHeaderColor = new(0.36f, 0.40f, 0.48f, 1f);
    private static readonly Color DividerColor = new(0.78f, 0.80f, 0.84f, 1f);
    private static readonly Color FooterBgColor = new(0.97f, 0.98f, 0.99f, 0.96f);

    public static void InitializeExisting()
    {
        BenchSlot[] allSlots = Object.FindObjectsOfType<BenchSlot>();
        foreach (JobStatus jobStatus in Object.FindObjectsOfType<JobStatus>())
        {
            if (jobStatus == null || !jobStatus.gameObject.activeInHierarchy)
            {
                continue;
            }

            ComputerSave activeSave = null;
            foreach (BenchSlot slot in allSlots)
            {
                if (slot != null && jobStatus.VisibleFor(slot))
                {
                    activeSave = slot.GetComputer();
                    break;
                }
            }

            UpdateDisplays(jobStatus, activeSave, ResolveJob(activeSave));
        }
    }

    public static void Cleanup()
    {
        foreach (KeyValuePair<JobStatus, JobStatusUiState> kv in States)
        {
            JobStatusUiState state = kv.Value;
            if (state == null)
            {
                continue;
            }

            DestroyFooter(state.JobFooter);
            DestroyFooter(state.NonJobFooter);
        }

        States.Clear();
    }

    private static void DestroyFooter(FooterPanelUi footer)
    {
        if (footer == null)
        {
            return;
        }

        if (footer.Root != null)
        {
            Object.Destroy(footer.Root);
        }

        foreach (AdjustedRect adj in footer.AdjustedRects)
        {
            if (adj?.Rect != null)
            {
                Vector2 min = adj.Rect.offsetMin;
                min.y = adj.OriginalOffsetMinY;
                adj.Rect.offsetMin = min;
            }
        }
    }

    private static Job ResolveJob(ComputerSave pc, int explicitJobId = 0)
    {
        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            return null;
        }

        if (explicitJobId != 0)
        {
            Job explicitJob = career.GetJob(explicitJobId);
            if (explicitJob != null)
            {
                return explicitJob;
            }
        }

        if (pc?.m_status != null && pc.m_status.jobID != 0)
        {
            return career.GetJob(pc.m_status.jobID);
        }

        return null;
    }

    internal static void UpdateDisplays(JobStatus jobStatus, ComputerSave pc, Job job)
    {
        if (jobStatus == null)
        {
            return;
        }

        JobStatusUiState state = EnsureUi(jobStatus);
        if (state == null)
        {
            return;
        }

        bool hasPc = pc != null && pc.caseID != null;
        int missingCables = 0;
        int missingCaseParts = 0;

        if (hasPc)
        {
            missingCables = pc.GetAllParts().Count(p => p != null && !p.IsConnected());
            if (pc.miscCaseSlots != null)
            {
                missingCaseParts = pc.miscCaseSlots.Count(installed => !installed);
            }
        }

        List<HiddenRequirementEntry> hiddenRequirements = CollectHiddenRequirements(job, pc);

        UpdateFooter(state.JobFooter, hasPc, missingCables, missingCaseParts, hiddenRequirements);
        UpdateFooter(state.NonJobFooter, hasPc, missingCables, missingCaseParts, null);
    }

    private static List<HiddenRequirementEntry> CollectHiddenRequirements(Job job, ComputerSave pc)
    {
        List<HiddenRequirementEntry> results = new();
        if (job == null)
        {
            return results;
        }

        List<Objective> objectives = job.GetObjectives();
        if (objectives == null || objectives.Count == 0)
        {
            return results;
        }

        foreach (Objective obj in objectives)
        {
            if (obj == null)
            {
                continue;
            }

            Objective.ObjectiveVisibilty visibility = obj.GetObjectUIVisibility(job);
            bool isHiddenFromUi = visibility == Objective.ObjectiveVisibilty.DoNotShow ||
                                  visibility == Objective.ObjectiveVisibilty.DiagnoseSubObjectiveHidden;
            if (!isHiddenFromUi)
            {
                continue;
            }

            results.Add(new HiddenRequirementEntry
            {
                Text = GetObjectiveDescription(job, obj),
                Complete = IsObjectiveSatisfied(job, pc, obj),
                IsOptionalHidden = obj.IsHidden()
            });
        }

        return results;
    }

    private static bool IsObjectiveSatisfied(Job job, ComputerSave pc, Objective obj)
    {
        if (obj == null)
        {
            return false;
        }

        if (obj.LatchSatisfied() && obj.IsSatisified())
        {
            return true;
        }

        if (job != null && pc != null)
        {
            try
            {
                return obj.TestSatisifiedBy(job, pc);
            }
            catch
            {
                // Fall back to cached satisfaction state if an objective expects extra context.
            }
        }

        return obj.IsSatisified();
    }

    private static string GetObjectiveDescription(Job job, Objective obj)
    {
        try
        {
            string description = obj.GetDescription(job);
            if (!string.IsNullOrEmpty(description))
            {
                return description.Trim();
            }
        }
        catch
        {
            // Fall back to enum name if localization or tag formatting fails.
        }

        return obj.GetObjectiveType().ToString();
    }

    private static void UpdateFooter(
        FooterPanelUi footer,
        bool hasPc,
        int missingCables,
        int missingCaseParts,
        List<HiddenRequirementEntry> hiddenRequirements)
    {
        if (footer?.Root == null)
        {
            return;
        }

        bool showHidden = hiddenRequirements != null && hiddenRequirements.Count > 0;
        bool showFooter = hasPc || showHidden;
        footer.Root.SetActive(showFooter);

        if (!showFooter)
        {
            ApplyFooterHeight(footer, 0f, visible: false);
            return;
        }

        float cursorY = -(footer.DividerHeight + footer.PaddingY);

        if (hasPc)
        {
            footer.CablesRow.Root.SetActive(true);
            PositionRow(footer.CablesRow, cursorY, footer.RowHeight, footer.LeftInset, footer.RightInset);
            bool cablesOk = missingCables == 0;
            string cablesText = cablesOk
                ? "All cables connected"
                : $"Missing cables ({missingCables})";
            SetRowState(footer.CablesRow, cablesText, cablesOk ? CompleteColor : IncompleteColor);

            cursorY -= footer.RowHeight + footer.RowGap;

            footer.CasePartsRow.Root.SetActive(true);
            PositionRow(footer.CasePartsRow, cursorY, footer.RowHeight, footer.LeftInset, footer.RightInset);
            bool casePartsOk = missingCaseParts == 0;
            string casePartsText = casePartsOk
                ? "All case components installed"
                : $"Missing case components ({missingCaseParts})";
            SetRowState(footer.CasePartsRow, casePartsText, casePartsOk ? CompleteColor : IncompleteColor);

            cursorY -= footer.RowHeight;
        }
        else
        {
            footer.CablesRow.Root.SetActive(false);
            footer.CasePartsRow.Root.SetActive(false);
        }

        if (showHidden)
        {
            if (hasPc)
            {
                cursorY -= footer.SectionGap;
                footer.HiddenDivider.SetActive(true);
                footer.HiddenDividerRect.offsetMin = new Vector2(footer.LeftInset * 0.5f, cursorY - footer.DividerHeight);
                footer.HiddenDividerRect.offsetMax = new Vector2(-footer.LeftInset * 0.5f, cursorY);
                cursorY -= footer.DividerHeight + footer.SectionGap;
            }
            else
            {
                footer.HiddenDivider.SetActive(false);
            }

            footer.HiddenHeader.SetActive(true);
            footer.HiddenHeaderRect.offsetMin = new Vector2(footer.LeftInset, cursorY - footer.HeaderHeight);
            footer.HiddenHeaderRect.offsetMax = new Vector2(-footer.RightInset, cursorY);
            cursorY -= footer.HeaderHeight + footer.RowGap;

            for (int i = 0; i < hiddenRequirements.Count; i++)
            {
                while (footer.HiddenRows.Count <= i)
                {
                    StatusRowUi newRow = CreateStatusRow(
                        $"HiddenRequirementRow_{footer.HiddenRows.Count}",
                        footer.Root.transform,
                        cursorY,
                        footer.RowHeight,
                        footer.LeftInset,
                        footer.RightInset,
                        footer.IconSize,
                        footer.IconTextGap,
                        footer.Font,
                        footer.FontSize,
                        wrapText: true);
                    footer.HiddenRows.Add(newRow);
                }

                HiddenRequirementEntry entry = hiddenRequirements[i];
                StatusRowUi row = footer.HiddenRows[i];
                row.Root.SetActive(true);
                PositionRow(row, cursorY, footer.RowHeight, footer.LeftInset, footer.RightInset);

                Color color = entry.Complete
                    ? CompleteColor
                    : (entry.IsOptionalHidden ? OptionalIncompleteColor : IncompleteColor);
                SetRowState(row, entry.Text, color);

                cursorY -= footer.RowHeight;
                if (i < hiddenRequirements.Count - 1)
                {
                    cursorY -= footer.RowGap;
                }
            }

            for (int i = hiddenRequirements.Count; i < footer.HiddenRows.Count; i++)
            {
                footer.HiddenRows[i].Root.SetActive(false);
            }
        }
        else
        {
            if (footer.HiddenDivider != null)
            {
                footer.HiddenDivider.SetActive(false);
            }

            if (footer.HiddenHeader != null)
            {
                footer.HiddenHeader.SetActive(false);
            }

            for (int i = 0; i < footer.HiddenRows.Count; i++)
            {
                footer.HiddenRows[i].Root.SetActive(false);
            }
        }

        float footerHeight = -cursorY + footer.PaddingY;
        ApplyFooterHeight(footer, footerHeight, visible: true);
    }

    private static void ApplyFooterHeight(FooterPanelUi footer, float footerHeight, bool visible)
    {
        if (footer.UsesVerticalLayout)
        {
            if (footer.LayoutElement != null)
            {
                footer.LayoutElement.minHeight = visible ? footerHeight : 0f;
                footer.LayoutElement.preferredHeight = visible ? footerHeight : 0f;
            }
            return;
        }

        if (visible && footer.RootRect != null)
        {
            footer.RootRect.offsetMin = new Vector2(4f, 4f);
            footer.RootRect.offsetMax = new Vector2(-4f, 4f + footerHeight);
        }

        float lift = visible ? footerHeight + 4f : 0f;
        foreach (AdjustedRect adj in footer.AdjustedRects)
        {
            if (adj?.Rect != null)
            {
                Vector2 min = adj.Rect.offsetMin;
                min.y = adj.OriginalOffsetMinY + lift;
                adj.Rect.offsetMin = min;
            }
        }
    }

    private static void PositionRow(StatusRowUi row, float topOffset, float rowHeight, float leftInset, float rightInset)
    {
        if (row?.Rect == null)
        {
            return;
        }

        row.Rect.offsetMin = new Vector2(leftInset, topOffset - rowHeight);
        row.Rect.offsetMax = new Vector2(-rightInset, topOffset);
    }

    private static void SetRowState(StatusRowUi row, string text, Color color)
    {
        if (row == null)
        {
            return;
        }

        if (row.SquareIcon != null)
        {
            row.SquareIcon.color = color;
        }

        if (row.Label != null)
        {
            row.Label.text = text;
            row.Label.color = color;
        }
    }

    private static JobStatusUiState EnsureUi(JobStatus jobStatus)
    {
        if (States.TryGetValue(jobStatus, out JobStatusUiState existing) &&
            (existing.JobFooter?.Root != null || existing.NonJobFooter?.Root != null))
        {
            return existing;
        }

        JobStatusUiState state = new();
        States[jobStatus] = state;

        Font font = SampleFont(jobStatus);
        int fontSize = SampleFontSize(jobStatus);

        if (jobStatus.m_jobContainer != null)
        {
            state.JobFooter = BuildFooterInContainer(
                jobStatus.m_jobContainer.transform,
                "PCBSJS_JobPcChecksFooter",
                font,
                fontSize,
                includeHiddenSection: true,
                jobStatus.m_objectiveContainer != null ? jobStatus.m_objectiveContainer.transform as RectTransform : null,
                jobStatus.m_partsContainer != null ? jobStatus.m_partsContainer.transform as RectTransform : null);
        }

        if (jobStatus.m_nonJobContainer != null)
        {
            state.NonJobFooter = BuildFooterInContainer(
                jobStatus.m_nonJobContainer.transform,
                "PCBSJS_NonJobPcChecksFooter",
                font,
                fontSize,
                includeHiddenSection: false,
                jobStatus.m_nonJobPartsContainer != null ? jobStatus.m_nonJobPartsContainer.transform as RectTransform : null);
        }

        return state;
    }

    private static FooterPanelUi BuildFooterInContainer(
        Transform container,
        string name,
        Font font,
        int fontSize,
        bool includeHiddenSection,
        params RectTransform[] contentRectsToLift)
    {
        float iconSize = Mathf.Round(fontSize * 0.85f);
        float rowHeight = Mathf.Round(fontSize * 1.45f);
        float paddingY = Mathf.Round(fontSize * 0.45f);
        float rowGap = Mathf.Round(fontSize * 0.25f);
        float leftInset = Mathf.Round(fontSize * 1.3f);
        float rightInset = Mathf.Round(fontSize * 0.6f);
        float iconTextGap = Mathf.Round(fontSize * 0.85f);
        float dividerHeight = 1.5f;
        float headerHeight = Mathf.Round(fontSize * 1.15f);
        float sectionGap = Mathf.Round(fontSize * 0.35f);
        float footerHeight = paddingY * 2f + rowHeight * 2f + rowGap + dividerHeight;

        GameObject root = UiHelper.CreateUIObject(name, container, trackForCleanup: false);
        RectTransform rootRt = root.GetComponent<RectTransform>();

        Image bg = root.AddComponent<Image>();
        bg.color = FooterBgColor;
        bg.raycastTarget = false;

        FooterPanelUi footer = new()
        {
            Root = root,
            RootRect = rootRt,
            Font = font,
            FontSize = fontSize,
            IconSize = iconSize,
            RowHeight = rowHeight,
            PaddingY = paddingY,
            RowGap = rowGap,
            LeftInset = leftInset,
            RightInset = rightInset,
            IconTextGap = iconTextGap,
            DividerHeight = dividerHeight,
            HeaderHeight = headerHeight,
            SectionGap = sectionGap
        };

        bool usesVerticalLayout = container.GetComponent<VerticalLayoutGroup>() != null;
        footer.UsesVerticalLayout = usesVerticalLayout;
        if (usesVerticalLayout)
        {
            LayoutElement le = root.AddComponent<LayoutElement>();
            le.minHeight = footerHeight;
            le.preferredHeight = footerHeight;
            le.flexibleHeight = 0f;
            le.flexibleWidth = 1f;
            footer.LayoutElement = le;
            root.transform.SetAsLastSibling();
        }
        else
        {
            rootRt.anchorMin = new Vector2(0f, 0f);
            rootRt.anchorMax = new Vector2(1f, 0f);
            rootRt.pivot = new Vector2(0.5f, 0f);
            rootRt.offsetMin = new Vector2(4f, 4f);
            rootRt.offsetMax = new Vector2(-4f, 4f + footerHeight);
            root.transform.SetAsLastSibling();

            foreach (RectTransform contentRt in contentRectsToLift)
            {
                if (contentRt == null || contentRt.parent != container)
                {
                    continue;
                }

                // Only lift bottom-anchored content panes so they do not overlap the footer.
                if (contentRt.anchorMin.y <= 0.05f)
                {
                    footer.AdjustedRects.Add(new AdjustedRect
                    {
                        Rect = contentRt,
                        OriginalOffsetMinY = contentRt.offsetMin.y
                    });
                }
            }
        }

        // Subtle horizontal divider at the top of the footer
        GameObject dividerGo = UiHelper.CreateUIObject("Divider", root.transform, trackForCleanup: false);
        RectTransform dividerRt = dividerGo.GetComponent<RectTransform>();
        dividerRt.anchorMin = new Vector2(0f, 1f);
        dividerRt.anchorMax = new Vector2(1f, 1f);
        dividerRt.pivot = new Vector2(0.5f, 1f);
        dividerRt.offsetMin = new Vector2(leftInset * 0.5f, -dividerHeight);
        dividerRt.offsetMax = new Vector2(-leftInset * 0.5f, 0f);
        Image dividerImg = dividerGo.AddComponent<Image>();
        dividerImg.color = DividerColor;
        dividerImg.raycastTarget = false;

        float topRowTopOffset = -(dividerHeight + paddingY);
        footer.CablesRow = CreateStatusRow(
            "CablesRow",
            root.transform,
            topRowTopOffset,
            rowHeight,
            leftInset,
            rightInset,
            iconSize,
            iconTextGap,
            font,
            fontSize,
            wrapText: false);

        float bottomRowTopOffset = topRowTopOffset - rowHeight - rowGap;
        footer.CasePartsRow = CreateStatusRow(
            "CaseComponentsRow",
            root.transform,
            bottomRowTopOffset,
            rowHeight,
            leftInset,
            rightInset,
            iconSize,
            iconTextGap,
            font,
            fontSize,
            wrapText: false);

        if (includeHiddenSection)
        {
            GameObject hiddenDividerGo = UiHelper.CreateUIObject("HiddenDivider", root.transform, trackForCleanup: false);
            RectTransform hiddenDividerRt = hiddenDividerGo.GetComponent<RectTransform>();
            hiddenDividerRt.anchorMin = new Vector2(0f, 1f);
            hiddenDividerRt.anchorMax = new Vector2(1f, 1f);
            hiddenDividerRt.pivot = new Vector2(0.5f, 1f);
            Image hiddenDividerImg = hiddenDividerGo.AddComponent<Image>();
            hiddenDividerImg.color = DividerColor;
            hiddenDividerImg.raycastTarget = false;
            hiddenDividerGo.SetActive(false);

            GameObject hiddenHeaderGo = UiHelper.CreateUIObject("HiddenHeader", root.transform, trackForCleanup: false);
            RectTransform hiddenHeaderRt = hiddenHeaderGo.GetComponent<RectTransform>();
            hiddenHeaderRt.anchorMin = new Vector2(0f, 1f);
            hiddenHeaderRt.anchorMax = new Vector2(1f, 1f);
            hiddenHeaderRt.pivot = new Vector2(0.5f, 1f);

            int headerFontSize = Mathf.Max(11, fontSize - 3);
            Text headerLabel = UiHelper.CreateText(
                "Label",
                hiddenHeaderGo.transform,
                "Hidden requirements",
                headerFontSize,
                HiddenHeaderColor,
                TextAnchor.MiddleLeft,
                FontStyle.Bold,
                font,
                track: false);
            headerLabel.raycastTarget = false;
            RectTransform headerLabelRt = headerLabel.rectTransform;
            headerLabelRt.anchorMin = Vector2.zero;
            headerLabelRt.anchorMax = Vector2.one;
            headerLabelRt.offsetMin = Vector2.zero;
            headerLabelRt.offsetMax = Vector2.zero;
            hiddenHeaderGo.SetActive(false);

            footer.HiddenDivider = hiddenDividerGo;
            footer.HiddenDividerRect = hiddenDividerRt;
            footer.HiddenHeader = hiddenHeaderGo;
            footer.HiddenHeaderRect = hiddenHeaderRt;
        }

        root.SetActive(false);
        return footer;
    }

    private static StatusRowUi CreateStatusRow(
        string name,
        Transform parent,
        float topOffset,
        float rowHeight,
        float leftInset,
        float rightInset,
        float iconSize,
        float iconTextGap,
        Font font,
        int fontSize,
        bool wrapText)
    {
        GameObject rowGo = UiHelper.CreateUIObject(name, parent, trackForCleanup: false);
        RectTransform rowRt = rowGo.GetComponent<RectTransform>();
        rowRt.anchorMin = new Vector2(0f, 1f);
        rowRt.anchorMax = new Vector2(1f, 1f);
        rowRt.pivot = new Vector2(0.5f, 1f);
        rowRt.offsetMin = new Vector2(leftInset, topOffset - rowHeight);
        rowRt.offsetMax = new Vector2(-rightInset, topOffset);

        GameObject iconGo = UiHelper.CreateUIObject("Icon", rowGo.transform, trackForCleanup: false);
        RectTransform iconRt = iconGo.GetComponent<RectTransform>();
        iconRt.anchorMin = new Vector2(0f, 0.5f);
        iconRt.anchorMax = new Vector2(0f, 0.5f);
        iconRt.pivot = new Vector2(0f, 0.5f);
        iconRt.anchoredPosition = Vector2.zero;
        iconRt.sizeDelta = new Vector2(iconSize, iconSize);
        Image iconImg = iconGo.AddComponent<Image>();
        iconImg.color = CompleteColor;
        iconImg.raycastTarget = false;

        Text label = UiHelper.CreateText(
            "Label",
            rowGo.transform,
            string.Empty,
            fontSize,
            CompleteColor,
            TextAnchor.MiddleLeft,
            FontStyle.Normal,
            font,
            track: false);
        label.raycastTarget = false;
        label.horizontalOverflow = wrapText ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
        label.verticalOverflow = wrapText ? VerticalWrapMode.Truncate : VerticalWrapMode.Overflow;
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = Mathf.Max(10, fontSize - (wrapText ? 8 : 6));
        label.resizeTextMaxSize = fontSize;

        RectTransform labelRt = label.rectTransform;
        labelRt.anchorMin = new Vector2(0f, 0f);
        labelRt.anchorMax = new Vector2(1f, 1f);
        labelRt.offsetMin = new Vector2(iconSize + iconTextGap, 0f);
        labelRt.offsetMax = Vector2.zero;

        return new StatusRowUi
        {
            Root = rowGo,
            Rect = rowRt,
            SquareIcon = iconImg,
            Label = label
        };
    }

    private static Font SampleFont(JobStatus jobStatus)
    {
        if (jobStatus.m_objectiveContainer?.m_objectivePrefab?.m_text?.font != null)
        {
            return jobStatus.m_objectiveContainer.m_objectivePrefab.m_text.font;
        }

        if (jobStatus.m_pcStatus?.m_text?.font != null)
        {
            return jobStatus.m_pcStatus.m_text.font;
        }

        return UiHelper.GetFont(jobStatus.transform);
    }

    private static int SampleFontSize(JobStatus jobStatus)
    {
        int raw = 0;
        if (jobStatus.m_objectiveContainer?.m_objectivePrefab?.m_text != null)
        {
            raw = jobStatus.m_objectiveContainer.m_objectivePrefab.m_text.fontSize;
        }
        else if (jobStatus.m_pcStatus?.m_text != null)
        {
            raw = jobStatus.m_pcStatus.m_text.fontSize;
        }

        return raw > 0 ? Mathf.Clamp(raw, 12, 36) : 18;
    }

    [HarmonyPatch(typeof(JobStatus), nameof(JobStatus.UpdateJob))]
    private static class UpdateJobPatch
    {
        private static void Postfix(JobStatus __instance, int jobId, ComputerSave save)
        {
            Job job = ResolveJob(save, jobId);
            UpdateDisplays(__instance, save, job);
        }
    }

    [HarmonyPatch(typeof(JobStatus), nameof(JobStatus.UpdatePC))]
    private static class UpdatePcPatch
    {
        private static void Postfix(JobStatus __instance, ComputerSave pc)
        {
            Job job = ResolveJob(pc);
            UpdateDisplays(__instance, pc, job);
        }
    }
}
