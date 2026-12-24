using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PCBSJS;

internal static class EmailAppPatches
{
    private class EmailAppState
    {
        public bool ActiveTabSelected;
        public GameObject TabBar;
        public Image InboxTabBg;
        public Image ActiveTabBg;
        public Text InboxTabText;
        public Text ActiveTabText;
        public GameObject HiddenOriginalInboxText;
    }

    private static readonly Dictionary<EmailApp, EmailAppState> AppStates = new();
    private static readonly Dictionary<EmailPane, GameObject> PaneShoppingPanels = new();
    private static readonly Dictionary<int, JobSwapReport> AnalyzedJobReports = new();

    private static readonly FieldInfo RowsField = AccessTools.Field(typeof(EmailApp), "m_rows");
    private static readonly FieldInfo SelectedRowField = AccessTools.Field(typeof(EmailApp), "m_selectedRow");
    private static readonly FieldInfo SelectedRowIndexField = AccessTools.Field(typeof(EmailApp), "m_selectedRowIndex");
    private static readonly MethodInfo LayoutMethod = AccessTools.Method(typeof(EmailApp), "Layout");

    private static readonly FieldInfo PaneEmailField = AccessTools.Field(typeof(EmailPane), "m_email");
    private static readonly FieldInfo PaneJobDetailsField = AccessTools.Field(typeof(EmailPane), "m_jobDetails");
    private static readonly FieldInfo JobDetailsJobField = AccessTools.Field(typeof(EmailJobDetails), "m_job");
    private static readonly FieldInfo InstallPartIdField = AccessTools.Field(typeof(InstallPartObjective), "m_partId");

    private static readonly Color ActiveTabColor = new(0.11f, 0.60f, 0.87f, 1f);
    private static readonly Color InactiveTabColor = new(0.07f, 0.40f, 0.62f, 1f);
    private static readonly Color HeaderBlue = new(0.17f, 0.27f, 0.47f, 1f);
    private static readonly Color BrokenHeaderRed = new(0.72f, 0.24f, 0.14f, 1f);
    private static readonly Color BrokenBadgeRed = new(0.82f, 0.26f, 0.16f, 1f);
    private static readonly Color UnavailableGray = new(0.50f, 0.54f, 0.60f, 1f);
    private static readonly Color SpecHeaderTeal = new(0.11f, 0.44f, 0.48f, 1f);
    private static readonly Color SwapHeaderAmber = new(0.58f, 0.36f, 0.08f, 1f);
    private static readonly Color SwapBtnGold = new(0.80f, 0.52f, 0.10f, 1f);
    private static readonly Color TargetUnmetRed = new(0.80f, 0.22f, 0.20f, 1f);
    private static readonly Color TargetMetBlue = new(0.14f, 0.48f, 0.68f, 1f);
    private static readonly Color CollateralBadgeAmber = new(0.76f, 0.45f, 0.08f, 1f);
    private static readonly Color ReturningPcPurple = new(0.46f, 0.24f, 0.72f, 1f);
    private static readonly Color KeepValueGreen = new(0.08f, 0.48f, 0.28f, 1f);
    private static readonly Color AddCartGreen = new(0.12f, 0.56f, 0.34f, 1f);
    private static readonly Color AddCartWarnAmber = new(0.76f, 0.46f, 0.08f, 1f);
    private static readonly Color SwapFooterBg = new(0.95f, 0.93f, 0.88f, 1f);
    private static readonly Color PasteReadyColor = new(0.11f, 0.62f, 0.45f, 1f);
    private static readonly Color PasteEmptyColor = new(0.28f, 0.36f, 0.50f, 1f);
    private static readonly Color PanelBg = new(0.92f, 0.94f, 0.97f, 1f);
    private static readonly Color RowBg = new(1f, 1f, 1f, 1f);
    private static readonly Color DarkText = new(0.12f, 0.14f, 0.18f, 1f);
    private static readonly Color MutedText = new(0.38f, 0.42f, 0.48f, 1f);

    // Job status strip colors (left vertical bar on EmailRow)
    private static readonly Color StatusNewColor = new(0.96f, 0.62f, 0.04f, 1f);        // Amber/Orange: New / Unaccepted
    private static readonly Color StatusInTransitColor = new(0.05f, 0.65f, 0.91f, 1f);  // Sky Blue: In Transit
    private static readonly Color StatusAtBayColor = new(0.55f, 0.36f, 0.96f, 1f);      // Purple: At Bay (Accepted)
    private static readonly Color StatusReadyCollectColor = new(0.13f, 0.77f, 0.37f, 1f); // Green: Ready for Collection (Finished)
    private static readonly Color StatusFinishedColor = new(0.58f, 0.64f, 0.72f, 1f);   // Slate Gray: Collected / Done
    private static readonly Color StatusRejectedColor = new(0.94f, 0.27f, 0.27f, 1f);   // Red: Expired / Rejected

    public static void InitializeExisting()
    {
        ShoppingListStore.OnChanged -= RefreshAllOpenEmailUis;
        ShoppingListStore.OnChanged += RefreshAllOpenEmailUis;

        foreach (EmailApp app in UnityEngine.Object.FindObjectsOfType<EmailApp>())
        {
            if (app != null && app.gameObject.activeInHierarchy)
            {
                EnsureTabBar(app);
                ApplyTabFilterAndLayout(app, scrollToTop: true);
            }
        }

        foreach (EmailPane pane in UnityEngine.Object.FindObjectsOfType<EmailPane>())
        {
            if (pane != null && pane.gameObject.activeInHierarchy)
            {
                RebuildShoppingListPanel(pane);
            }
        }

        foreach (EmailJobDetails details in UnityEngine.Object.FindObjectsOfType<EmailJobDetails>())
        {
            if (details != null && details.gameObject.activeInHierarchy)
            {
                ApplyObjectivePartHyperlinks(details);
            }
        }
    }

    public static void Cleanup()
    {
        ShoppingListStore.OnChanged -= RefreshAllOpenEmailUis;

        foreach (ObjectivePartLinkHandler handler in UnityEngine.Object.FindObjectsOfType<ObjectivePartLinkHandler>())
        {
            if (handler != null)
            {
                UnityEngine.Object.Destroy(handler);
            }
        }

        foreach (KeyValuePair<EmailApp, EmailAppState> kv in AppStates)
        {
            EmailApp app = kv.Key;
            EmailAppState state = kv.Value;

            if (state.HiddenOriginalInboxText != null)
            {
                state.HiddenOriginalInboxText.SetActive(true);
            }

            if (app != null && RowsField?.GetValue(app) is List<EmailRowBase> rows)
            {
                foreach (EmailRowBase row in rows)
                {
                    if (row != null)
                    {
                        row.gameObject.SetActive(true);
                    }
                }
                LayoutMethod?.Invoke(app, null);
            }
        }

        AppStates.Clear();
        PaneShoppingPanels.Clear();
        AnalyzedJobReports.Clear();
    }

    public static void RefreshAllOpenEmailUis()
    {
        foreach (EmailApp app in UnityEngine.Object.FindObjectsOfType<EmailApp>())
        {
            if (app != null && app.gameObject.activeInHierarchy)
            {
                UpdateTabLabels(app);
                ApplyTabFilterAndLayout(app);
            }
        }

        foreach (EmailPane pane in UnityEngine.Object.FindObjectsOfType<EmailPane>())
        {
            if (pane != null && pane.gameObject.activeInHierarchy)
            {
                RebuildShoppingListPanel(pane);
            }
        }
    }

    public static void FocusJob(EmailApp app, int jobId)
    {
        if (app == null)
        {
            return;
        }

        EnsureTabBar(app);
        Job job = ShoppingListStore.FindJobById(jobId);
        if (AppStates.TryGetValue(app, out EmailAppState state))
        {
            if (state.ActiveTabSelected && !ShoppingListStore.IsActiveJob(job))
            {
                state.ActiveTabSelected = false;
                UpdateTabVisuals(state);
            }
        }

        ApplyTabFilterAndLayout(app);
        app.SetJobFocusFromID(jobId);
    }

    private static EmailAppState EnsureTabBar(EmailApp app)
    {
        if (app == null)
        {
            return null;
        }

        if (AppStates.TryGetValue(app, out EmailAppState existing) && existing.TabBar != null)
        {
            return existing;
        }

        EmailAppState state = new();
        AppStates[app] = state;

        if (app.m_inbox == null)
        {
            return state;
        }

        Transform inboxParent = app.m_inbox.transform.parent;
        if (inboxParent == null)
        {
            return state;
        }

        // Locate the native "Inbox" header sibling above m_inbox
        RectTransform headerTarget = null;
        Text originalInboxText = null;
        for (int i = 0; i < inboxParent.childCount; i++)
        {
            Transform child = inboxParent.GetChild(i);
            if (child == app.m_inbox.transform || child.name.StartsWith("PCBSJS_"))
            {
                continue;
            }

            Text txt = child.GetComponentInChildren<Text>(true);
            if (txt != null && txt.text != null && txt.text.IndexOf("Inbox", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                headerTarget = child as RectTransform;
                originalInboxText = txt;
                break;
            }
        }

        Font font = originalInboxText != null ? originalInboxText.font : UiHelper.GetFont(app.transform);
        int fontSize = originalInboxText != null ? Mathf.Clamp(originalInboxText.fontSize - 2, 16, 26) : 20;

        GameObject tabBar;
        if (headerTarget != null)
        {
            if (originalInboxText != null)
            {
                state.HiddenOriginalInboxText = originalInboxText.gameObject;
                originalInboxText.gameObject.SetActive(false);
            }

            tabBar = UiHelper.CreateUIObject("PCBSJS_EmailTabBar", headerTarget);
            RectTransform rt = tabBar.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }
        else
        {
            tabBar = UiHelper.CreateUIObject("PCBSJS_EmailTabBar", inboxParent);
            RectTransform rt = tabBar.GetComponent<RectTransform>();
            RectTransform inboxRt = app.m_inbox.transform as RectTransform;
            rt.anchorMin = new Vector2(inboxRt.anchorMin.x, inboxRt.anchorMax.y);
            rt.anchorMax = new Vector2(inboxRt.anchorMax.x, inboxRt.anchorMax.y);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.sizeDelta = new Vector2(0f, 52f);
            rt.anchoredPosition = Vector2.zero;
        }

        HorizontalLayoutGroup hlg = tabBar.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = 2f;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = true;
        hlg.childForceExpandHeight = true;

        Button inboxBtn = UiHelper.CreateButton("PCBSJS_TabInbox", tabBar.transform, "Inbox", ActiveTabColor, Color.white, fontSize, () =>
        {
            state.ActiveTabSelected = false;
            UpdateTabVisuals(state);
            ApplyTabFilterAndLayout(app, scrollToTop: true);
        }, font, track: false);

        Button activeBtn = UiHelper.CreateButton("PCBSJS_TabActive", tabBar.transform, "Active", InactiveTabColor, Color.white, fontSize, () =>
        {
            state.ActiveTabSelected = true;
            UpdateTabVisuals(state);
            ApplyTabFilterAndLayout(app, scrollToTop: true);
        }, font, track: false);

        state.TabBar = tabBar;
        state.InboxTabBg = inboxBtn.GetComponent<Image>();
        state.ActiveTabBg = activeBtn.GetComponent<Image>();
        state.InboxTabText = inboxBtn.GetComponentInChildren<Text>();
        state.ActiveTabText = activeBtn.GetComponentInChildren<Text>();

        UpdateTabVisuals(state);
        UpdateTabLabels(app);
        return state;
    }

    private static void UpdateTabVisuals(EmailAppState state)
    {
        if (state == null || state.InboxTabBg == null || state.ActiveTabBg == null)
        {
            return;
        }

        state.InboxTabBg.color = state.ActiveTabSelected ? InactiveTabColor : ActiveTabColor;
        state.ActiveTabBg.color = state.ActiveTabSelected ? ActiveTabColor : InactiveTabColor;
        state.InboxTabText.color = state.ActiveTabSelected ? new Color(0.85f, 0.92f, 0.98f, 1f) : Color.white;
        state.ActiveTabText.color = state.ActiveTabSelected ? Color.white : new Color(0.85f, 0.92f, 0.98f, 1f);
    }

    private static void UpdateTabLabels(EmailApp app)
    {
        if (app == null || !AppStates.TryGetValue(app, out EmailAppState state) || state.ActiveTabText == null)
        {
            return;
        }

        if (RowsField?.GetValue(app) is List<EmailRowBase> rows)
        {
            int activeCount = rows.Count(r => r != null && ShoppingListStore.IsActiveJob(r.GetEmail() as Job));
            state.ActiveTabText.text = $"Active ({activeCount})";
            state.InboxTabText.text = $"Inbox ({rows.Count})";
        }
    }

    private static void ApplyTabFilterAndLayout(EmailApp app, bool scrollToTop = false)
    {
        if (app == null || app.m_inbox == null || app.m_rowPrefab == null)
        {
            return;
        }

        EmailAppState state = EnsureTabBar(app);
        if (state == null)
        {
            return;
        }

        if (RowsField?.GetValue(app) is not List<EmailRowBase> rows)
        {
            return;
        }

        UpdateTabLabels(app);

        float verticalPos = app.m_inbox.verticalNormalizedPosition;
        float height = (app.m_rowPrefab.transform as RectTransform).rect.height;
        int visibleIndex = 0;
        EmailRowBase firstVisible = null;

        foreach (EmailRowBase row in rows)
        {
            if (row == null) continue;

            ApplyJobStatusColor(row);

            bool visible = !state.ActiveTabSelected || ShoppingListStore.IsActiveJob(row.GetEmail() as Job);
            if (row.gameObject.activeSelf != visible)
            {
                row.gameObject.SetActive(visible);
            }

            if (visible)
            {
                if (firstVisible == null) firstVisible = row;
                RectTransform rt = row.transform as RectTransform;
                rt.offsetMin = new Vector2(rt.offsetMin.x, app.m_initialOffset - visibleIndex * (height + app.m_spacing) - height);
                rt.offsetMax = new Vector2(rt.offsetMax.x, rt.offsetMin.y + height);
                visibleIndex++;
            }
        }

        RectTransform contentRt = app.m_inbox.content.transform as RectTransform;
        contentRt.offsetMin = new Vector2(contentRt.offsetMin.x, 0f);
        contentRt.offsetMax = new Vector2(contentRt.offsetMax.x, 0f - app.m_initialOffset + (height + app.m_spacing) * visibleIndex);
        if (scrollToTop)
        {
            app.m_inbox.StopMovement();
            Canvas.ForceUpdateCanvases();
            app.m_inbox.verticalNormalizedPosition = 1f;
        }
        else
        {
            app.m_inbox.verticalNormalizedPosition = Mathf.Clamp01(verticalPos);
        }

        EmailRowBase selected = SelectedRowField?.GetValue(app) as EmailRowBase;
        if (selected != null && !selected.gameObject.activeSelf)
        {
            if (firstVisible != null)
            {
                app.OnClickRow(firstVisible);
            }
            else
            {
                SelectedRowField?.SetValue(app, null);
                SelectedRowIndexField?.SetValue(app, 0);
                app.m_pane?.Clear();
            }
        }
        else if (selected == null && firstVisible != null)
        {
            app.OnClickRow(firstVisible);
        }
    }

    private static void RebuildShoppingListPanel(EmailPane pane)
    {
        if (pane == null || pane.m_pane == null || pane.m_pane.content == null)
        {
            return;
        }

        if (PaneShoppingPanels.TryGetValue(pane, out GameObject oldPanel) && oldPanel != null)
        {
            UnityEngine.Object.Destroy(oldPanel);
        }
        PaneShoppingPanels.Remove(pane);

        IEmail email = PaneEmailField?.GetValue(pane) as IEmail;
        if (email is not Job job || job.GetJobType() == JobDesc.Type.MESSAGE)
        {
            return;
        }

        EmailJobDetails jobDetails = PaneJobDetailsField?.GetValue(pane) as EmailJobDetails;
        float topOffset;
        if (jobDetails != null)
        {
            RectTransform detailsRt = jobDetails.transform as RectTransform;
            LayoutRebuilder.ForceRebuildLayoutImmediate(detailsRt);
            topOffset = -detailsRt.anchoredPosition.y + detailsRt.rect.height + 12f;
        }
        else
        {
            topOffset = pane.m_pane.content.sizeDelta.y + 12f;
        }

        Font font = UiHelper.GetFont(pane.transform);
        GameObject panel = UiHelper.CreateUIObject("PCBSJS_ShoppingListPanel", pane.m_pane.content);
        PaneShoppingPanels[pane] = panel;

        Image panelBg = UiHelper.AddImage(panel, PanelBg);
        RectTransform panelRt = panel.GetComponent<RectTransform>();
        panelRt.anchorMin = new Vector2(0f, 1f);
        panelRt.anchorMax = new Vector2(1f, 1f);
        panelRt.pivot = new Vector2(0.5f, 1f);
        panelRt.offsetMin = new Vector2(16f, 0f);
        panelRt.offsetMax = new Vector2(-16f, 0f);

        VerticalLayoutGroup vlg = panel.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(0, 0, 0, 8);
        vlg.spacing = 4f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        ContentSizeFitter csf = panel.AddComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // Header bar
        GameObject header = UiHelper.CreateUIObject("Header", panel.transform, trackForCleanup: false);
        UiHelper.AddImage(header, HeaderBlue);
        LayoutElement headerLe = header.AddComponent<LayoutElement>();
        headerLe.preferredHeight = 36f;

        HorizontalLayoutGroup headerHlg = header.AddComponent<HorizontalLayoutGroup>();
        headerHlg.padding = new RectOffset(10, 8, 4, 4);
        headerHlg.spacing = 8f;
        headerHlg.childAlignment = TextAnchor.MiddleLeft;
        headerHlg.childControlWidth = true;
        headerHlg.childControlHeight = true;
        headerHlg.childForceExpandWidth = false;
        headerHlg.childForceExpandHeight = true;

        int plannedCost = ShoppingListStore.GetPlannedCostForJob(job.GetId());
        int budget = job.GetBudget();
        bool overBudget = budget > 0 && plannedCost > budget;
        string headerLabel = budget > 0
            ? $"Shopping List  (${plannedCost} / ${budget})"
            : $"Shopping List  (${plannedCost})";

        Text titleTxt = UiHelper.CreateText("Title", header.transform, headerLabel, 15,
            overBudget ? new Color(1f, 0.55f, 0.55f, 1f) : Color.white,
            TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
        LayoutElement titleLe = titleTxt.gameObject.AddComponent<LayoutElement>();
        titleLe.flexibleWidth = 1f;

        Button designBtn = UiHelper.CreateButton("DesignRigBtn", header.transform, "Design Rig",
            new Color(0.18f, 0.52f, 0.34f, 1f), Color.white, 13, () =>
            {
                OS os = pane.GetComponentInParent<OS>();
                OsNavigation.OpenRigDesigner(os, job);
            }, font, track: false);
        LayoutElement designLe = designBtn.gameObject.AddComponent<LayoutElement>();
        designLe.preferredWidth = 88f;
        designLe.preferredHeight = 26f;

        if (ShoppingListStore.IsActiveJob(job))
        {
            bool hasCopiedSpec = ShoppingListStore.CopiedWillItRunSpec != null;
            Button pasteBtn = UiHelper.CreateButton("PasteSpecBtn", header.transform, "Paste Spec",
                hasCopiedSpec ? PasteReadyColor : PasteEmptyColor,
                hasCopiedSpec ? Color.white : new Color(0.75f, 0.80f, 0.88f, 1f),
                13, () =>
                {
                    ShoppingListStore.PasteWillItRunSpecToJob(job.GetId());
                }, font, track: false);
            pasteBtn.interactable = hasCopiedSpec;
            LayoutElement pasteLe = pasteBtn.gameObject.AddComponent<LayoutElement>();
            pasteLe.preferredWidth = 92f;
            pasteLe.preferredHeight = 26f;

            Button shopBtn = UiHelper.CreateButton("ShopForJobBtn", header.transform, "Shop for Job →",
                ActiveTabColor, Color.white, 13, () =>
                {
                    OS os = pane.GetComponentInParent<OS>();
                    OsNavigation.OpenShopForJob(os, job);
                }, font, track: false);
            LayoutElement btnLe = shopBtn.gameObject.AddComponent<LayoutElement>();
            btnLe.preferredWidth = 124f;
            btnLe.preferredHeight = 26f;
        }

        // Items list
        List<JobShoppingItem> items = ShoppingListStore.GetItemsForJob(job.GetId());
        if (items.Count == 0)
        {
            GameObject emptyRow = UiHelper.CreateUIObject("EmptyHint", panel.transform, trackForCleanup: false);
            LayoutElement emptyLe = emptyRow.AddComponent<LayoutElement>();
            emptyLe.preferredHeight = 26f;
            Text emptyTxt = UiHelper.CreateText("Text", emptyRow.transform,
                "  No parts linked yet. Click 'Shop for Job' to buy parts for this job.",
                13, MutedText, TextAnchor.MiddleLeft, FontStyle.Italic, font, track: false);
            emptyTxt.rectTransform.anchorMin = Vector2.zero;
            emptyTxt.rectTransform.anchorMax = Vector2.one;
            emptyTxt.rectTransform.offsetMin = new Vector2(8f, 0f);
            emptyTxt.rectTransform.offsetMax = new Vector2(-8f, 0f);
        }
        else
        {
            foreach (JobShoppingItem item in items)
            {
                BuildShoppingItemRow(panel.transform, pane, job, item, font);
            }
        }

        if (ShoppingListStore.IsActiveJob(job))
        {
            BuildBrokenPartsSection(panel.transform, job, plannedCost, budget, font);
        }

        WillItRunSpecSnapshot pastedSpec = ShoppingListStore.GetWillItRunSpecForJob(job.GetId());
        if (pastedSpec != null)
        {
            BuildWillItRunSpecSection(panel.transform, pane, job, pastedSpec, font);
        }

        if (JobSwapAnalyzer.CanAnalyzeJob(job))
        {
            BuildSwapAnalyzerSection(panel.transform, pane, job, font);
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(panelRt);
        panelRt.anchoredPosition = new Vector2(0f, -topOffset);

        float neededHeight = topOffset + panelRt.rect.height + 16f;
        if (pane.m_pane.content.sizeDelta.y < neededHeight)
        {
            pane.m_pane.content.sizeDelta = new Vector2(pane.m_pane.content.sizeDelta.x, neededHeight);
        }
    }

    private static void BuildShoppingItemRow(Transform parent, EmailPane pane, Job job, JobShoppingItem item, Font font)
    {
        GameObject row = UiHelper.CreateUIObject("ItemRow", parent, trackForCleanup: false);
        UiHelper.AddImage(row, RowBg);
        LayoutElement rowLe = row.AddComponent<LayoutElement>();
        rowLe.preferredHeight = 28f;

        HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(10, 6, 2, 2);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;

        PartDesc pd = PartsDatabase.GetDesc(item.PartId);
        string partName = pd != null ? $"{pd.m_manufacturer} {pd.m_partName}".Trim() : item.PartId;
        string qtySuffix = item.Quantity > 1 ? $"  x{item.Quantity}" : string.Empty;
        string categoryLabel = pd != null ? GetPartCategoryLabel(pd.m_type) : null;
        string displayLabel = !string.IsNullOrEmpty(categoryLabel)
            ? $"<b>{categoryLabel}:</b> {partName}{qtySuffix}"
            : partName + qtySuffix;

        Text nameTxt = UiHelper.CreateText("PartName", row.transform, displayLabel, 13, DarkText,
            TextAnchor.MiddleLeft, FontStyle.Normal, font, track: false);
        nameTxt.supportRichText = true;
        LayoutElement nameLe = nameTxt.gameObject.AddComponent<LayoutElement>();
        nameLe.flexibleWidth = 1f;

        Text costTxt = UiHelper.CreateText("Cost", row.transform, $"${item.UnitCost * item.Quantity}", 13, MutedText,
            TextAnchor.MiddleRight, FontStyle.Normal, font, track: false);
        LayoutElement costLe = costTxt.gameObject.AddComponent<LayoutElement>();
        costLe.preferredWidth = 54f;

        string statusLabel = ShoppingListStore.GetDisplayStatus(job, item);
        Color badgeColor = statusLabel switch
        {
            "In Cart" => new Color(0.85f, 0.58f, 0.10f, 1f),
            "Installed" => new Color(0.15f, 0.62f, 0.45f, 1f),
            "Ready" or "Delivered" => new Color(0.20f, 0.65f, 0.25f, 1f),
            _ => new Color(0.18f, 0.48f, 0.78f, 1f)
        };

        GameObject badge = UiHelper.CreateUIObject("StatusBadge", row.transform, trackForCleanup: false);
        UiHelper.AddImage(badge, badgeColor);
        LayoutElement badgeLe = badge.AddComponent<LayoutElement>();
        badgeLe.preferredWidth = 86f;
        badgeLe.preferredHeight = 20f;

        Text badgeTxt = UiHelper.CreateText("Text", badge.transform, statusLabel, 12, Color.white,
            TextAnchor.MiddleCenter, FontStyle.Bold, font, track: false);
        badgeTxt.rectTransform.anchorMin = Vector2.zero;
        badgeTxt.rectTransform.anchorMax = Vector2.one;
        badgeTxt.rectTransform.offsetMin = Vector2.zero;
        badgeTxt.rectTransform.offsetMax = Vector2.zero;

        Button removeBtn = UiHelper.CreateButton("RemoveBtn", row.transform, "×",
            new Color(0.75f, 0.25f, 0.25f, 1f), Color.white, 14, () =>
            {
                if (item.Status == ShoppingItemStatus.InCart)
                {
                    ShopAppPatches.RemovePartFromCart(item.PartId, item.Quantity);
                }
                ShoppingListStore.RemoveItemFromJob(job.GetId(), item);
                RebuildShoppingListPanel(pane);
            }, font, track: false);
        LayoutElement rmLe = removeBtn.gameObject.AddComponent<LayoutElement>();
        rmLe.preferredWidth = 22f;
        rmLe.preferredHeight = 20f;
    }

    private static string GetPartCategoryLabel(PartDesc.Type type)
    {
        return type switch
        {
            PartDesc.Type.CPU => "CPU",
            PartDesc.Type.MOTHERBOARD => "Motherboard",
            PartDesc.Type.AIR_COOLER or PartDesc.Type.LIQUID_COOLER => "CPU Cooler",
            PartDesc.Type.CPU_BLOCK => "CPU Block",
            PartDesc.Type.GPU or PartDesc.Type.WATER_COOLED_GPU or PartDesc.Type.LIQUID_GPU => "GPU",
            PartDesc.Type.RAM => "RAM",
            PartDesc.Type.HDD => "HDD",
            PartDesc.Type.SSD => "SSD",
            PartDesc.Type.M2 => "M.2 SSD",
            PartDesc.Type.PSU => "PSU",
            PartDesc.Type.CASE => "Case",
            PartDesc.Type.CASE_FAN => "Case Fan",
            PartDesc.Type.CASE_PART => "Case Part",
            PartDesc.Type.LIGHTING => "Lighting",
            PartDesc.Type.CABLE => "Cable",
            PartDesc.Type.RADIATOR => "Radiator",
            PartDesc.Type.RESERVOIR => "Reservoir",
            PartDesc.Type.PIPES => "Pipes",
            PartDesc.Type.PIPE_CONNECTORS => "Fittings",
            PartDesc.Type.PIPE_COOLANT => "Coolant",
            PartDesc.Type.Monitors => "Monitor",
            PartDesc.Type.Keyboards => "Keyboard",
            PartDesc.Type.Mice => "Mouse",
            PartDesc.Type.MousePads => "Mouse Pad",
            PartDesc.Type.Headsets => "Headset",
            PartDesc.Type.Microphones => "Microphone",
            _ => null
        };
    }

    private static void BuildBrokenPartsSection(Transform parent, Job job, int plannedCost, int budget, Font font)
    {
        ComputerSave startPc = job?.GetStartComputer();
        if (startPc == null)
        {
            return;
        }

        List<PartDesc> brokenParts = startPc.GetAllParts()
            .Where(p => p != null && !p.IsProxy() && p.IsBroken())
            .Select(p => p.GetPart())
            .Where(pd => pd != null)
            .OrderBy(pd => GetBrokenPartSortOrder(pd.m_type))
            .ThenBy(pd => !string.IsNullOrEmpty(pd.m_uiName) ? pd.m_uiName : (pd.m_partName ?? pd.m_id), StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (brokenParts.Count == 0)
        {
            return;
        }

        int jobId = job.GetId();
        CareerStatus career = CareerStatus.Get();

        // Count broken instances per PartId on startPc vs live PC (to detect already-replaced parts)
        Dictionary<string, int> startBrokenById = new();
        foreach (PartDesc pd in brokenParts)
        {
            startBrokenById.TryGetValue(pd.m_id, out int count);
            startBrokenById[pd.m_id] = count + 1;
        }

        Dictionary<string, int> liveBrokenById = new();
        ComputerSave livePc = job.GetComputer();
        if (livePc != null)
        {
            foreach (PartInstance pi in livePc.GetAllParts())
            {
                if (pi == null || pi.IsProxy() || !pi.IsBroken()) continue;
                string pid = pi.GetPartId();
                if (string.IsNullOrEmpty(pid)) continue;
                liveBrokenById.TryGetValue(pid, out int count);
                liveBrokenById[pid] = count + 1;
            }
        }
        else
        {
            foreach (KeyValuePair<string, int> kv in startBrokenById)
            {
                liveBrokenById[kv.Key] = kv.Value;
            }
        }

        // Build per-PartId queue of covered statuses (Replaced first, then Shopping List items by progress)
        List<JobShoppingItem> jobItems = ShoppingListStore.GetItemsForJob(jobId);
        Dictionary<string, Queue<string>> statusQueues = new();
        foreach (KeyValuePair<string, int> kv in startBrokenById)
        {
            string pid = kv.Key;
            int startCount = kv.Value;
            liveBrokenById.TryGetValue(pid, out int liveCount);
            int replacedCount = Mathf.Max(0, startCount - liveCount);

            Queue<string> queue = new();
            for (int i = 0; i < replacedCount; i++)
            {
                queue.Enqueue("Replaced");
            }

            IEnumerable<JobShoppingItem> matchingItems = jobItems
                .Where(item => item.PartId == pid && item.Quantity > 0)
                .OrderBy(item => item.Status == ShoppingItemStatus.Delivered ? 0 : (item.Status == ShoppingItemStatus.Ordered ? 1 : 2));

            foreach (JobShoppingItem item in matchingItems)
            {
                string statusLabel = ShoppingListStore.GetDisplayStatus(job, item);
                for (int i = 0; i < item.Quantity; i++)
                {
                    queue.Enqueue(statusLabel);
                }
            }

            statusQueues[pid] = queue;
        }

        // Count working, non-job-locked copies already owned in player inventory
        Dictionary<string, int> ownedById = new();
        if (career != null)
        {
            foreach (PartInstance inv in career.GetInventory())
            {
                if (inv == null || inv.IsBroken() || inv.GetJobId() != 0) continue;
                string pid = inv.GetPartId();
                if (string.IsNullOrEmpty(pid) || !startBrokenById.ContainsKey(pid)) continue;
                ownedById.TryGetValue(pid, out int count);
                ownedById[pid] = count + 1;
            }
        }

        // Count broken parts per display category so duplicates get "#1", "#2" suffixes
        Dictionary<string, int> categoryTotals = new();
        foreach (PartDesc pd in brokenParts)
        {
            string cat = GetPartCategoryLabel(pd.m_type) ?? pd.m_type.ToString();
            categoryTotals.TryGetValue(cat, out int count);
            categoryTotals[cat] = count + 1;
        }

        GameObject spacer = UiHelper.CreateUIObject("BrokenSpacer", parent, trackForCleanup: false);
        LayoutElement spacerLe = spacer.AddComponent<LayoutElement>();
        spacerLe.preferredHeight = 4f;

        GameObject header = UiHelper.CreateUIObject("BrokenPartsHeader", parent, trackForCleanup: false);
        UiHelper.AddImage(header, BrokenHeaderRed);
        LayoutElement headerLe = header.AddComponent<LayoutElement>();
        headerLe.preferredHeight = 30f;

        HorizontalLayoutGroup headerHlg = header.AddComponent<HorizontalLayoutGroup>();
        headerHlg.padding = new RectOffset(10, 8, 3, 3);
        headerHlg.spacing = 6f;
        headerHlg.childAlignment = TextAnchor.MiddleLeft;
        headerHlg.childControlWidth = true;
        headerHlg.childControlHeight = true;
        headerHlg.childForceExpandWidth = false;
        headerHlg.childForceExpandHeight = true;

        int totalReplacementCost = brokenParts.Sum(pd => pd.m_price);
        string title = brokenParts.Count == 1
            ? $"Broken Part  (1 part • ${totalReplacementCost})"
            : $"Broken Parts  ({brokenParts.Count} parts • Total: ${totalReplacementCost})";

        Text titleTxt = UiHelper.CreateText("BrokenTitle", header.transform, title, 13, Color.white,
            TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
        LayoutElement titleLe = titleTxt.gameObject.AddComponent<LayoutElement>();
        titleLe.flexibleWidth = 1f;

        int remainingBudget = budget > 0 ? budget - plannedCost : 0;
        Dictionary<string, int> categorySeen = new();

        foreach (PartDesc pd in brokenParts)
        {
            string baseCat = GetPartCategoryLabel(pd.m_type) ?? pd.m_type.ToString();
            categorySeen.TryGetValue(baseCat, out int idx);
            idx++;
            categorySeen[baseCat] = idx;

            string slotLabel = categoryTotals[baseCat] > 1 ? $"{baseCat} #{idx}" : baseCat;
            string coveredStatus = statusQueues.TryGetValue(pd.m_id, out Queue<string> q) && q.Count > 0
                ? q.Dequeue()
                : null;
            ownedById.TryGetValue(pd.m_id, out int ownedCount);

            BuildBrokenPartRow(parent, jobId, pd, slotLabel, coveredStatus, ownedCount, budget, remainingBudget, career, font);
        }
    }

    private static void BuildBrokenPartRow(
        Transform parent, int jobId, PartDesc part, string slotLabel, string coveredStatus,
        int ownedCount, int budget, int remainingBudget, CareerStatus career, Font font)
    {
        GameObject row = UiHelper.CreateUIObject("BrokenPartRow_" + slotLabel, parent, trackForCleanup: false);
        UiHelper.AddImage(row, RowBg);
        LayoutElement rowLe = row.AddComponent<LayoutElement>();
        rowLe.preferredHeight = 30f;

        HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(8, 6, 3, 3);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;

        GameObject slotBadge = UiHelper.CreateUIObject("SlotBadge", row.transform, trackForCleanup: false);
        UiHelper.AddImage(slotBadge, BrokenBadgeRed);
        LayoutElement slotLe = slotBadge.AddComponent<LayoutElement>();
        slotLe.preferredWidth = 84f;
        slotLe.preferredHeight = 20f;

        Text slotTxt = UiHelper.CreateText("Text", slotBadge.transform, slotLabel, 11, Color.white,
            TextAnchor.MiddleCenter, FontStyle.Bold, font, track: false);
        slotTxt.rectTransform.anchorMin = Vector2.zero;
        slotTxt.rectTransform.anchorMax = Vector2.one;
        slotTxt.rectTransform.offsetMin = Vector2.zero;
        slotTxt.rectTransform.offsetMax = Vector2.zero;

        string partName = !string.IsNullOrEmpty(part.m_uiName)
            ? part.m_uiName
            : $"{part.m_manufacturer} {part.m_partName}".Trim();
        string displayName = string.IsNullOrEmpty(coveredStatus) && ownedCount > 0
            ? $"{partName}  <color=#2E7D32>(Own: {ownedCount})</color>"
            : partName;

        Text nameTxt = UiHelper.CreateText("PartName", row.transform, displayName, 13, DarkText,
            TextAnchor.MiddleLeft, FontStyle.Normal, font, track: false);
        nameTxt.supportRichText = true;
        LayoutElement nameLe = nameTxt.gameObject.AddComponent<LayoutElement>();
        nameLe.flexibleWidth = 1f;

        Text costTxt = UiHelper.CreateText("Cost", row.transform, $"${part.m_price}", 13, MutedText,
            TextAnchor.MiddleRight, FontStyle.Normal, font, track: false);
        LayoutElement costLe = costTxt.gameObject.AddComponent<LayoutElement>();
        costLe.preferredWidth = 54f;

        if (!string.IsNullOrEmpty(coveredStatus))
        {
            Color badgeColor = coveredStatus switch
            {
                "In Cart" => new Color(0.85f, 0.58f, 0.10f, 1f),
                "Replaced" or "Installed" => new Color(0.15f, 0.62f, 0.45f, 1f),
                "Ready" or "Delivered" => new Color(0.20f, 0.65f, 0.25f, 1f),
                _ => new Color(0.18f, 0.48f, 0.78f, 1f)
            };

            GameObject statusBadge = UiHelper.CreateUIObject("StatusBadge", row.transform, trackForCleanup: false);
            UiHelper.AddImage(statusBadge, badgeColor);
            LayoutElement badgeLe = statusBadge.AddComponent<LayoutElement>();
            badgeLe.preferredWidth = 86f;
            badgeLe.preferredHeight = 20f;

            string badgeText = coveredStatus.StartsWith("Ordered", StringComparison.Ordinal)
                ? coveredStatus
                : $"{coveredStatus} ✓";
            Text badgeTxt = UiHelper.CreateText("Text", statusBadge.transform, badgeText, 11, Color.white,
                TextAnchor.MiddleCenter, FontStyle.Bold, font, track: false);
            badgeTxt.rectTransform.anchorMin = Vector2.zero;
            badgeTxt.rectTransform.anchorMax = Vector2.one;
            badgeTxt.rectTransform.offsetMin = Vector2.zero;
            badgeTxt.rectTransform.offsetMax = Vector2.zero;
            return;
        }

        bool canOrder = part.m_inShop && !part.IsOneTimePurchase() && (career == null || career.IsAvailableInShop(part));
        if (canOrder)
        {
            bool fitsBudget = budget <= 0 || part.m_price <= remainingBudget;
            Color btnColor = fitsBudget ? AddCartGreen : AddCartWarnAmber;

            PartDesc targetPart = part;
            Button orderBtn = UiHelper.CreateButton("OrderSameBtn", row.transform, "+ Cart",
                btnColor, Color.white, 12, () =>
                {
                    ShopAppPatches.AddPartToCartForJob(jobId, targetPart, 1);
                }, font, track: false);
            LayoutElement btnLe = orderBtn.gameObject.AddComponent<LayoutElement>();
            btnLe.preferredWidth = 86f;
            btnLe.preferredHeight = 22f;
        }
        else
        {
            GameObject unavailBadge = UiHelper.CreateUIObject("UnavailableBadge", row.transform, trackForCleanup: false);
            UiHelper.AddImage(unavailBadge, UnavailableGray);
            LayoutElement unavailLe = unavailBadge.AddComponent<LayoutElement>();
            unavailLe.preferredWidth = 86f;
            unavailLe.preferredHeight = 20f;

            string unavailLabel = part.m_inShop ? "Locked" : "Not in Shop";
            Text unavailTxt = UiHelper.CreateText("Text", unavailBadge.transform, unavailLabel, 11, Color.white,
                TextAnchor.MiddleCenter, FontStyle.Bold, font, track: false);
            unavailTxt.rectTransform.anchorMin = Vector2.zero;
            unavailTxt.rectTransform.anchorMax = Vector2.one;
            unavailTxt.rectTransform.offsetMin = Vector2.zero;
            unavailTxt.rectTransform.offsetMax = Vector2.zero;
        }
    }

    private static int GetBrokenPartSortOrder(PartDesc.Type type)
    {
        return type switch
        {
            PartDesc.Type.CPU => 0,
            PartDesc.Type.MOTHERBOARD => 1,
            PartDesc.Type.AIR_COOLER or PartDesc.Type.LIQUID_COOLER or PartDesc.Type.CPU_BLOCK => 2,
            PartDesc.Type.GPU or PartDesc.Type.WATER_COOLED_GPU or PartDesc.Type.LIQUID_GPU => 3,
            PartDesc.Type.RAM => 4,
            PartDesc.Type.M2 => 5,
            PartDesc.Type.SSD => 6,
            PartDesc.Type.HDD => 7,
            PartDesc.Type.PSU => 8,
            PartDesc.Type.CASE_FAN => 9,
            _ => 10
        };
    }

    private static void BuildWillItRunSpecSection(Transform parent, EmailPane pane, Job job, WillItRunSpecSnapshot spec, Font font)
    {
        GameObject spacer = UiHelper.CreateUIObject("SpecSpacer", parent, trackForCleanup: false);
        LayoutElement spacerLe = spacer.AddComponent<LayoutElement>();
        spacerLe.preferredHeight = 4f;

        GameObject specHeader = UiHelper.CreateUIObject("WillItRunHeader", parent, trackForCleanup: false);
        UiHelper.AddImage(specHeader, SpecHeaderTeal);
        LayoutElement headerLe = specHeader.AddComponent<LayoutElement>();
        headerLe.preferredHeight = 30f;

        HorizontalLayoutGroup headerHlg = specHeader.AddComponent<HorizontalLayoutGroup>();
        headerHlg.padding = new RectOffset(10, 6, 3, 3);
        headerHlg.spacing = 6f;
        headerHlg.childAlignment = TextAnchor.MiddleLeft;
        headerHlg.childControlWidth = true;
        headerHlg.childControlHeight = true;
        headerHlg.childForceExpandWidth = false;
        headerHlg.childForceExpandHeight = true;

        string title = string.IsNullOrEmpty(spec.SpecLabel)
            ? $"Will It Run: {spec.GameName}"
            : $"Will It Run: {spec.GameName} ({spec.SpecLabel})";
        Text titleTxt = UiHelper.CreateText("SpecTitle", specHeader.transform, title, 13, Color.white,
            TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
        LayoutElement titleLe = titleTxt.gameObject.AddComponent<LayoutElement>();
        titleLe.flexibleWidth = 1f;

        Button clearBtn = UiHelper.CreateButton("ClearSpecBtn", specHeader.transform, "×",
            new Color(0.75f, 0.25f, 0.25f, 1f), Color.white, 14, () =>
            {
                ShoppingListStore.ClearWillItRunSpecForJob(job.GetId());
                RebuildShoppingListPanel(pane);
            }, font, track: false);
        LayoutElement clearLe = clearBtn.gameObject.AddComponent<LayoutElement>();
        clearLe.preferredWidth = 22f;
        clearLe.preferredHeight = 20f;

        // Compact numeric specs row: RAM | VRAM | Storage
        GameObject metricsRow = UiHelper.CreateUIObject("SpecMetricsRow", parent, trackForCleanup: false);
        UiHelper.AddImage(metricsRow, RowBg);
        LayoutElement metricsLe = metricsRow.AddComponent<LayoutElement>();
        metricsLe.preferredHeight = 26f;

        HorizontalLayoutGroup metricsHlg = metricsRow.AddComponent<HorizontalLayoutGroup>();
        metricsHlg.padding = new RectOffset(10, 10, 2, 2);
        metricsHlg.spacing = 8f;
        metricsHlg.childAlignment = TextAnchor.MiddleLeft;
        metricsHlg.childControlWidth = true;
        metricsHlg.childControlHeight = true;
        metricsHlg.childForceExpandWidth = true;
        metricsHlg.childForceExpandHeight = true;

        BuildSpecMetricCell(metricsRow.transform, "RAM", spec.Ram, font);
        BuildSpecMetricCell(metricsRow.transform, "VRAM", spec.Vram, font);
        BuildSpecMetricCell(metricsRow.transform, "Storage", spec.Storage, font);

        BuildSpecPartRow(parent, "CPU", spec.Cpu, font);
        BuildSpecPartRow(parent, "GPU", spec.Gpu, font);
    }

    private static void BuildSpecMetricCell(Transform parent, string label, string value, Font font)
    {
        Text txt = UiHelper.CreateText("Metric_" + label, parent,
            $"<b>{label}:</b> {(string.IsNullOrEmpty(value) ? "-" : value)}",
            13, DarkText, TextAnchor.MiddleLeft, FontStyle.Normal, font, track: false);
        txt.supportRichText = true;
    }

    private static void BuildSpecPartRow(Transform parent, string label, string value, Font font)
    {
        GameObject row = UiHelper.CreateUIObject("SpecRow_" + label, parent, trackForCleanup: false);
        UiHelper.AddImage(row, RowBg);
        LayoutElement rowLe = row.AddComponent<LayoutElement>();
        rowLe.preferredHeight = 26f;

        HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(10, 10, 2, 2);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;

        Text labelTxt = UiHelper.CreateText("Label", row.transform, label, 13, MutedText,
            TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
        LayoutElement labelLe = labelTxt.gameObject.AddComponent<LayoutElement>();
        labelLe.preferredWidth = 44f;

        Text valTxt = UiHelper.CreateText("Value", row.transform, string.IsNullOrEmpty(value) ? "-" : value,
            13, DarkText, TextAnchor.MiddleLeft, FontStyle.Normal, font, track: false);
        LayoutElement valLe = valTxt.gameObject.AddComponent<LayoutElement>();
        valLe.flexibleWidth = 1f;
    }

    private static void BuildSwapAnalyzerSection(Transform parent, EmailPane pane, Job job, Font font)
    {
        GameObject spacer = UiHelper.CreateUIObject("SwapSpacer", parent, trackForCleanup: false);
        LayoutElement spacerLe = spacer.AddComponent<LayoutElement>();
        spacerLe.preferredHeight = 4f;

        int jobId = job.GetId();
        bool hasReport = AnalyzedJobReports.TryGetValue(jobId, out JobSwapReport report) && report != null;

        GameObject header = UiHelper.CreateUIObject("SwapAnalyzerHeader", parent, trackForCleanup: false);
        UiHelper.AddImage(header, SwapHeaderAmber);
        LayoutElement headerLe = header.AddComponent<LayoutElement>();
        headerLe.preferredHeight = 30f;

        HorizontalLayoutGroup headerHlg = header.AddComponent<HorizontalLayoutGroup>();
        headerHlg.padding = new RectOffset(10, 6, 3, 3);
        headerHlg.spacing = 6f;
        headerHlg.childAlignment = TextAnchor.MiddleLeft;
        headerHlg.childControlWidth = true;
        headerHlg.childControlHeight = true;
        headerHlg.childForceExpandWidth = false;
        headerHlg.childForceExpandHeight = true;

        bool isReturningPc = !string.IsNullOrEmpty(job.GetPersistPCId());

        if (!hasReport)
        {
            Text titleTxt = UiHelper.CreateText("SwapTitle", header.transform, "Swap Analyzer", 13, Color.white,
                TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
            LayoutElement titleLe = titleTxt.gameObject.AddComponent<LayoutElement>();
            titleLe.flexibleWidth = 1f;

            if (isReturningPc)
            {
                AddReturningPcBadge(header.transform, font);
            }

            Button analyzeBtn = UiHelper.CreateButton("AnalyzeSwapsBtn", header.transform, "Analyze Swaps",
                SwapBtnGold, Color.white, 13, () =>
                {
                    AnalyzedJobReports[jobId] = JobSwapAnalyzer.Analyze(job);
                    RebuildShoppingListPanel(pane);
                }, font, track: false);
            LayoutElement analyzeLe = analyzeBtn.gameObject.AddComponent<LayoutElement>();
            analyzeLe.preferredWidth = 120f;
            analyzeLe.preferredHeight = 24f;
            return;
        }

        // Refresh live budget numbers from ShoppingListStore
        report.PlannedCost = ShoppingListStore.GetPlannedCostForJob(jobId);
        report.RemainingBudget = report.Budget > 0 ? report.Budget - report.PlannedCost : 0;
        report.RemainingBudgetWithGrace = report.Budget > 0 ? report.BudgetWithGrace - report.PlannedCost : 0;

        string brandSuffix = report.BrandRequirements.Count > 0
            ? $" • Brand: {string.Join(", ", report.BrandRequirements.ToArray())}"
            : string.Empty;
        string benchSuffix = report.BenchmarkTarget > 0
            ? $" • 3DMark: {report.ProjectedBenchmarkScore}/{report.BenchmarkTarget}"
            : string.Empty;
        string overBudgetSuffix = report.ExceedsBudget ? " • OVER BUDGET" : string.Empty;
        string summaryTitle = $"Swap Plan  ({report.Rows.Count} swaps • Cost: ${report.TotalRecommendedSwapCost} • Keep: +${report.TotalKeepValue}{benchSuffix}{brandSuffix}{overBudgetSuffix})";
        Text reportTitleTxt = UiHelper.CreateText("SwapTitle", header.transform, summaryTitle, 13, Color.white,
            TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
        LayoutElement reportTitleLe = reportTitleTxt.gameObject.AddComponent<LayoutElement>();
        reportTitleLe.flexibleWidth = 1f;

        if (isReturningPc)
        {
            AddReturningPcBadge(header.transform, font);
        }

        Button closeBtn = UiHelper.CreateButton("CloseSwapBtn", header.transform, "×",
            new Color(0.75f, 0.25f, 0.25f, 1f), Color.white, 14, () =>
            {
                AnalyzedJobReports.Remove(jobId);
                RebuildShoppingListPanel(pane);
            }, font, track: false);
        LayoutElement closeLe = closeBtn.gameObject.AddComponent<LayoutElement>();
        closeLe.minWidth = 24f;
        closeLe.preferredWidth = 24f;
        closeLe.preferredHeight = 22f;

        // Dedicated action bar row for + Cart All and Re-run buttons
        GameObject actionBar = UiHelper.CreateUIObject("SwapActionBar", parent, trackForCleanup: false);
        UiHelper.AddImage(actionBar, SwapFooterBg);
        LayoutElement actionLe = actionBar.AddComponent<LayoutElement>();
        actionLe.preferredHeight = 30f;

        HorizontalLayoutGroup actionHlg = actionBar.AddComponent<HorizontalLayoutGroup>();
        actionHlg.padding = new RectOffset(8, 8, 3, 3);
        actionHlg.spacing = 8f;
        actionHlg.childAlignment = TextAnchor.MiddleRight;
        actionHlg.childControlWidth = true;
        actionHlg.childControlHeight = true;
        actionHlg.childForceExpandWidth = false;
        actionHlg.childForceExpandHeight = false;

        List<SwappablePartRow> buyableRows = report.Rows.Where(r => r.RecommendedPart != null && r.RecommendedQuantity > 0).ToList();
        if (buyableRows.Count > 0)
        {
            Color cartAllColor = report.ExceedsBudget ? AddCartWarnAmber : AddCartGreen;
            Button cartAllBtn = UiHelper.CreateButton("CartAllSwapsBtn", actionBar.transform, "+ Cart All",
                cartAllColor, Color.white, 12, () =>
                {
                    foreach (SwappablePartRow r in buyableRows)
                    {
                        ShopAppPatches.AddPartToCartForJob(jobId, r.RecommendedPart, r.RecommendedQuantity);
                    }
                    AnalyzedJobReports[jobId] = JobSwapAnalyzer.Analyze(job);
                    RebuildShoppingListPanel(pane);
                }, font, track: false);
            LayoutElement cartAllLe = cartAllBtn.gameObject.AddComponent<LayoutElement>();
            cartAllLe.minWidth = 92f;
            cartAllLe.preferredWidth = 92f;
            cartAllLe.preferredHeight = 24f;
        }

        Button rerunBtn = UiHelper.CreateButton("RerunSwapBtn", actionBar.transform, "Re-run",
            SwapBtnGold, Color.white, 12, () =>
            {
                AnalyzedJobReports[jobId] = JobSwapAnalyzer.Analyze(job);
                RebuildShoppingListPanel(pane);
            }, font, track: false);
        LayoutElement rerunLe = rerunBtn.gameObject.AddComponent<LayoutElement>();
        rerunLe.minWidth = 76f;
        rerunLe.preferredWidth = 76f;
        rerunLe.preferredHeight = 24f;

        if (report.Rows.Count == 0)
        {
            GameObject emptyRow = UiHelper.CreateUIObject("SwapEmptyRow", parent, trackForCleanup: false);
            UiHelper.AddImage(emptyRow, RowBg);
            LayoutElement emptyLe = emptyRow.AddComponent<LayoutElement>();
            emptyLe.preferredHeight = 26f;
            string emptyMsg = !string.IsNullOrEmpty(report.FailureReason)
                ? $"  {report.FailureReason}"
                : (report.KeptParts.Count > 0
                    ? "  No additional swaps fit within remaining budget."
                    : "  All unlocked parts are already planned or none are swappable.");
            Text emptyTxt = UiHelper.CreateText("Text", emptyRow.transform, emptyMsg,
                13, MutedText, TextAnchor.MiddleLeft, FontStyle.Italic, font, track: false);
            emptyTxt.rectTransform.anchorMin = Vector2.zero;
            emptyTxt.rectTransform.anchorMax = Vector2.one;
            emptyTxt.rectTransform.offsetMin = new Vector2(8f, 0f);
            emptyTxt.rectTransform.offsetMax = new Vector2(-8f, 0f);
        }
        else
        {
            foreach (SwappablePartRow swapRow in report.Rows)
            {
                BuildSwapResultRow(parent, job, report, swapRow, font);
            }
        }

        // Footer summary row
        GameObject footer = UiHelper.CreateUIObject("SwapFooter", parent, trackForCleanup: false);
        UiHelper.AddImage(footer, SwapFooterBg);
        LayoutElement footerLe = footer.AddComponent<LayoutElement>();
        footerLe.preferredHeight = 26f;

        HorizontalLayoutGroup footerHlg = footer.AddComponent<HorizontalLayoutGroup>();
        footerHlg.padding = new RectOffset(10, 10, 2, 2);
        footerHlg.spacing = 8f;
        footerHlg.childAlignment = TextAnchor.MiddleLeft;
        footerHlg.childControlWidth = true;
        footerHlg.childControlHeight = true;
        footerHlg.childForceExpandWidth = false;
        footerHlg.childForceExpandHeight = true;

        string budgetText;
        if (report.Budget > 0)
        {
            budgetText = report.BudgetWithGrace > report.Budget
                ? $"<b>Remaining Budget:</b> ${report.RemainingBudget} (w/ grace: ${report.RemainingBudgetWithGrace})"
                : $"<b>Remaining Budget:</b> ${report.RemainingBudget}";
        }
        else
        {
            budgetText = "<b>Budget:</b> No limit";
        }

        Text budgetTxt = UiHelper.CreateText("FooterBudget", footer.transform, budgetText, 12, DarkText,
            TextAnchor.MiddleLeft, FontStyle.Normal, font, track: false);
        budgetTxt.supportRichText = true;
        LayoutElement budgetLe = budgetTxt.gameObject.AddComponent<LayoutElement>();
        budgetLe.flexibleWidth = 1f;

        Text collateralTxt = UiHelper.CreateText("FooterCollateral", footer.transform,
            $"Plan Cost: <b>${report.TotalRecommendedSwapCost}</b>  •  Keep: <b>+${report.TotalKeepValue}</b>", 12, KeepValueGreen,
            TextAnchor.MiddleRight, FontStyle.Normal, font, track: false);
        collateralTxt.supportRichText = true;
        LayoutElement colLe = collateralTxt.gameObject.AddComponent<LayoutElement>();
        colLe.preferredWidth = 220f;

        if (report.KeptParts.Count > 0)
        {
            GameObject keptRow = UiHelper.CreateUIObject("SwapKeptRow", parent, trackForCleanup: false);
            UiHelper.AddImage(keptRow, SwapFooterBg);
            LayoutElement keptLe = keptRow.AddComponent<LayoutElement>();
            keptLe.minHeight = 20f;

            HorizontalLayoutGroup keptHlg = keptRow.AddComponent<HorizontalLayoutGroup>();
            keptHlg.padding = new RectOffset(10, 10, 1, 3);
            keptHlg.childAlignment = TextAnchor.MiddleLeft;
            keptHlg.childControlWidth = true;
            keptHlg.childControlHeight = true;
            keptHlg.childForceExpandWidth = true;
            keptHlg.childForceExpandHeight = false;

            string keptSummary = string.Join(", ", report.KeptParts.Select(k => $"{k.SlotLabel} (+${k.KeepValue})").ToArray());
            Text keptTxt = UiHelper.CreateText("KeptText", keptRow.transform,
                $"<i>Kept in PC (not swapped): {keptSummary}</i>", 11, MutedText,
                TextAnchor.MiddleLeft, FontStyle.Normal, font, track: false);
            keptTxt.supportRichText = true;
            keptTxt.horizontalOverflow = HorizontalWrapMode.Wrap;
            keptTxt.verticalOverflow = VerticalWrapMode.Overflow;
        }
    }

    private static void AddReturningPcBadge(Transform parent, Font font)
    {
        GameObject badge = UiHelper.CreateUIObject("ReturningPcBadge", parent, trackForCleanup: false);
        UiHelper.AddImage(badge, ReturningPcPurple);
        LayoutElement badgeLe = badge.AddComponent<LayoutElement>();
        badgeLe.preferredWidth = 90f;
        badgeLe.preferredHeight = 20f;

        Text badgeTxt = UiHelper.CreateText("Text", badge.transform, "Returning PC",
            11, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold, font, track: false);
        badgeTxt.rectTransform.anchorMin = Vector2.zero;
        badgeTxt.rectTransform.anchorMax = Vector2.one;
        badgeTxt.rectTransform.offsetMin = Vector2.zero;
        badgeTxt.rectTransform.offsetMax = Vector2.zero;
    }

    private static void BuildSwapResultRow(Transform parent, Job job, JobSwapReport report, SwappablePartRow row, Font font)
    {
        GameObject card = UiHelper.CreateUIObject("SwapRow_" + row.SlotLabel, parent, trackForCleanup: false);
        UiHelper.AddImage(card, RowBg);
        LayoutElement cardLe = card.AddComponent<LayoutElement>();
        cardLe.minHeight = 46f;

        VerticalLayoutGroup vlg = card.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(8, 6, 4, 4);
        vlg.spacing = 3f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        // Top line: [Target/Collateral badge] Slot: Original Part Name      Keep: +$XXX
        GameObject topLine = UiHelper.CreateUIObject("TopLine", card.transform, trackForCleanup: false);
        LayoutElement topLe = topLine.AddComponent<LayoutElement>();
        topLe.minHeight = 19f;

        HorizontalLayoutGroup topHlg = topLine.AddComponent<HorizontalLayoutGroup>();
        topHlg.spacing = 6f;
        topHlg.childAlignment = TextAnchor.MiddleLeft;
        topHlg.childControlWidth = true;
        topHlg.childControlHeight = true;
        topHlg.childForceExpandWidth = false;
        topHlg.childForceExpandHeight = false;

        Color roleColor = row.Role switch
        {
            SwapRole.TargetUnmet => TargetUnmetRed,
            SwapRole.TargetMet => TargetMetBlue,
            _ => CollateralBadgeAmber
        };
        string roleLabel = row.Role switch
        {
            SwapRole.TargetUnmet => "Target (Unmet)",
            SwapRole.TargetMet => "Target (Met)",
            _ => "Collateral"
        };

        GameObject roleBadge = UiHelper.CreateUIObject("RoleBadge", topLine.transform, trackForCleanup: false);
        UiHelper.AddImage(roleBadge, roleColor);
        LayoutElement badgeLe = roleBadge.AddComponent<LayoutElement>();
        badgeLe.preferredWidth = 96f;
        badgeLe.preferredHeight = 18f;

        Text roleTxt = UiHelper.CreateText("Text", roleBadge.transform, roleLabel,
            11, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold, font, track: false);
        roleTxt.rectTransform.anchorMin = Vector2.zero;
        roleTxt.rectTransform.anchorMax = Vector2.one;
        roleTxt.rectTransform.offsetMin = Vector2.zero;
        roleTxt.rectTransform.offsetMax = Vector2.zero;

        Text origTxt = UiHelper.CreateText("OrigPart", topLine.transform,
            $"<b>{row.SlotLabel}:</b> {row.OriginalPartName}", 12, DarkText,
            TextAnchor.MiddleLeft, FontStyle.Normal, font, track: false);
        origTxt.supportRichText = true;
        origTxt.horizontalOverflow = HorizontalWrapMode.Wrap;
        origTxt.verticalOverflow = VerticalWrapMode.Overflow;
        LayoutElement origLe = origTxt.gameObject.AddComponent<LayoutElement>();
        origLe.flexibleWidth = 1f;

        Text keepTxt = UiHelper.CreateText("KeepVal", topLine.transform,
            $"Keep: <b>+${row.KeepValue}</b>", 12, KeepValueGreen,
            TextAnchor.MiddleRight, FontStyle.Normal, font, track: false);
        keepTxt.supportRichText = true;
        LayoutElement keepLe = keepTxt.gameObject.AddComponent<LayoutElement>();
        keepLe.preferredWidth = 86f;

        // Bottom line: Swap -> Recommended Part ($Cost) [note]       [+ Cart]
        GameObject botLine = UiHelper.CreateUIObject("BotLine", card.transform, trackForCleanup: false);
        LayoutElement botLe = botLine.AddComponent<LayoutElement>();
        botLe.minHeight = 20f;

        HorizontalLayoutGroup botHlg = botLine.AddComponent<HorizontalLayoutGroup>();
        botHlg.spacing = 6f;
        botHlg.childAlignment = TextAnchor.MiddleLeft;
        botHlg.childControlWidth = true;
        botHlg.childControlHeight = true;
        botHlg.childForceExpandWidth = false;
        botHlg.childForceExpandHeight = false;

        string recLabel;
        if (row.RecommendedPart != null)
        {
            string qtyPrefix = row.RecommendedQuantity > 1 ? $"{row.RecommendedQuantity}× " : string.Empty;
            string noteSuffix = !string.IsNullOrEmpty(row.Note) ? $"  ({row.Note})" : string.Empty;
            recLabel = $"  Swap → {qtyPrefix}{row.RecommendedPart.m_uiName}  (${row.SwapCost}){noteSuffix}";
        }
        else if (row.IsFreeRemoval)
        {
            string noteSuffix = !string.IsNullOrEmpty(row.Note) ? $"  ({row.Note})" : string.Empty;
            recLabel = $"  Remove ($0){noteSuffix}";
        }
        else if (row.ReplacementOptional && !string.IsNullOrEmpty(row.Note))
        {
            recLabel = $"  {row.Note}";
        }
        else
        {
            string noteSuffix = !string.IsNullOrEmpty(row.Note) ? $"  ({row.Note})" : string.Empty;
            recLabel = $"  No compatible new shop part currently unlocked{noteSuffix}";
        }

        Text recTxt = UiHelper.CreateText("RecPart", botLine.transform, recLabel, 12, MutedText,
            TextAnchor.MiddleLeft, FontStyle.Normal, font, track: false);
        recTxt.horizontalOverflow = HorizontalWrapMode.Wrap;
        recTxt.verticalOverflow = VerticalWrapMode.Overflow;
        LayoutElement recLe = recTxt.gameObject.AddComponent<LayoutElement>();
        recLe.flexibleWidth = 1f;

        if (row.RecommendedPart != null)
        {
            bool fitsBudget = report.Budget <= 0 || row.SwapCost <= report.RemainingBudgetWithGrace;
            Color btnColor = fitsBudget ? AddCartGreen : AddCartWarnAmber;
            string btnLabel = row.RecommendedQuantity > 1 ? $"+ Cart (×{row.RecommendedQuantity})" : "+ Cart";

            Button addBtn = UiHelper.CreateButton("AddToCartBtn", botLine.transform, btnLabel,
                btnColor, Color.white, 11, () =>
                {
                    ShopAppPatches.AddPartToCartForJob(job.GetId(), row.RecommendedPart, row.RecommendedQuantity);
                }, font, track: false);
            LayoutElement addLe = addBtn.gameObject.AddComponent<LayoutElement>();
            addLe.preferredWidth = row.RecommendedQuantity > 1 ? 82f : 64f;
            addLe.preferredHeight = 20f;
        }
    }

    private static void ApplyObjectivePartHyperlinks(EmailJobDetails details)
    {
        if (details == null || details.m_objectives == null)
        {
            return;
        }

        Job job = JobDetailsJobField?.GetValue(details) as Job;
        if (job == null)
        {
            return;
        }

        List<PartDesc> objectiveParts = new();
        foreach (Objective obj in job.GetObjectives())
        {
            if (obj is InstallPartObjective installObj)
            {
                string partId = InstallPartIdField?.GetValue(installObj) as string;
                PartDesc pd = !string.IsNullOrEmpty(partId) ? PartsDatabase.GetDesc(partId) : null;
                if (pd != null && pd.m_inShop && !string.IsNullOrEmpty(pd.m_uiName) && !objectiveParts.Any(p => p.m_id == pd.m_id))
                {
                    objectiveParts.Add(pd);
                }
            }
        }

        ObjectivePartLinkHandler handler = details.m_objectives.GetComponent<ObjectivePartLinkHandler>();
        if (objectiveParts.Count == 0)
        {
            if (handler != null)
            {
                handler.ClearLinks();
            }
            return;
        }

        Text textComp = details.m_objectives;
        textComp.supportRichText = true;
        textComp.raycastTarget = true;

        string currentText = textComp.text ?? string.Empty;
        List<ObjectivePartLinkHandler.PartLinkSpan> spans = new();

        const string openTag = "<color=#1565C0><b>";
        const string closeTag = "</b></color>";

        foreach (PartDesc pd in objectiveParts)
        {
            string partName = pd.m_uiName;
            int searchFrom = 0;
            while (true)
            {
                int idx = currentText.IndexOf(partName, searchFrom, StringComparison.Ordinal);
                if (idx < 0)
                {
                    break;
                }

                // Avoid double-wrapping if already tagged
                bool alreadyWrapped = idx >= openTag.Length &&
                    currentText.Substring(idx - openTag.Length, openTag.Length) == openTag;
                if (alreadyWrapped)
                {
                    spans.Add(new ObjectivePartLinkHandler.PartLinkSpan
                    {
                        StartIndex = idx,
                        EndIndex = idx + partName.Length,
                        Part = pd
                    });
                    searchFrom = idx + partName.Length;
                    continue;
                }

                currentText = currentText.Substring(0, idx) + openTag + partName + closeTag + currentText.Substring(idx + partName.Length);
                int nameStart = idx + openTag.Length;
                int nameEnd = nameStart + partName.Length;

                // Shift previously recorded spans that come after this insertion
                int shift = openTag.Length + closeTag.Length;
                for (int i = 0; i < spans.Count; i++)
                {
                    if (spans[i].StartIndex >= idx)
                    {
                        spans[i].StartIndex += shift;
                        spans[i].EndIndex += shift;
                    }
                }

                spans.Add(new ObjectivePartLinkHandler.PartLinkSpan
                {
                    StartIndex = nameStart,
                    EndIndex = nameEnd,
                    Part = pd
                });

                searchFrom = nameEnd + closeTag.Length;
            }
        }

        textComp.text = currentText;

        if (handler == null)
        {
            handler = textComp.gameObject.AddComponent<ObjectivePartLinkHandler>();
        }
        handler.Configure(textComp, job, spans);
    }

    private sealed class ObjectivePartLinkHandler : MonoBehaviour, IPointerClickHandler
    {
        public sealed class PartLinkSpan
        {
            public int StartIndex;
            public int EndIndex;
            public PartDesc Part;
        }

        private Text _text;
        private Job _job;
        private List<PartLinkSpan> _spans = new();

        public void Configure(Text text, Job job, List<PartLinkSpan> spans)
        {
            _text = text;
            _job = job;
            _spans = spans ?? new List<PartLinkSpan>();
        }

        public void ClearLinks()
        {
            _spans.Clear();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (_text == null || _spans.Count == 0)
            {
                return;
            }

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_text.rectTransform, eventData.position, eventData.pressEventCamera, out Vector2 localPoint))
            {
                return;
            }

            TextGenerator gen = _text.cachedTextGenerator;
            if (gen == null || gen.characterCount == 0 || gen.lineCount == 0)
            {
                return;
            }

            float scale = _text.pixelsPerUnit > 0f ? 1f / _text.pixelsPerUnit : 1f;
            IList<UICharInfo> chars = gen.characters;
            IList<UILineInfo> lines = gen.lines;

            // Find which line was clicked
            int clickedLine = -1;
            for (int l = 0; l < lines.Count; l++)
            {
                float topY = lines[l].topY * scale;
                float bottomY = topY - lines[l].height * scale;
                if (localPoint.y <= topY + 2f && localPoint.y >= bottomY - 2f)
                {
                    clickedLine = l;
                    break;
                }
            }

            if (clickedLine < 0)
            {
                return;
            }

            int lineStart = lines[clickedLine].startCharIdx;
            int lineEnd = clickedLine + 1 < lines.Count ? lines[clickedLine + 1].startCharIdx : chars.Count;

            foreach (PartLinkSpan span in _spans)
            {
                int start = Mathf.Max(span.StartIndex, lineStart);
                int end = Mathf.Min(span.EndIndex, lineEnd);
                if (start >= end || end > chars.Count)
                {
                    continue;
                }

                float minX = float.MaxValue;
                float maxX = float.MinValue;
                for (int c = start; c < end; c++)
                {
                    if (chars[c].charWidth <= 0f) continue;
                    float x0 = chars[c].cursorPos.x * scale;
                    float x1 = x0 + chars[c].charWidth * scale;
                    if (x0 < minX) minX = x0;
                    if (x1 > maxX) maxX = x1;
                }

                if (minX <= maxX && localPoint.x >= minX - 4f && localPoint.x <= maxX + 4f)
                {
                    OS os = _text.GetComponentInParent<OS>();
                    OsNavigation.OpenShopToPart(os, _job, span.Part);
                    return;
                }
            }
        }
    }

    private static void ApplyJobStatusColor(EmailRowBase row)
    {
        if (row == null || row.m_jobHighlight == null)
        {
            return;
        }

        if (row.GetEmail() is not Job job || job.GetJobType() == JobDesc.Type.MESSAGE)
        {
            return;
        }

        Image highlightImg = row.m_jobHighlight.GetComponent<Image>() ?? row.m_jobHighlight.GetComponentInChildren<Image>(true);
        if (highlightImg == null)
        {
            return;
        }

        highlightImg.color = job.GetStatus() switch
        {
            Job.Status.NEW or Job.Status.READ => StatusNewColor,
            Job.Status.IN_TRANSIT => StatusInTransitColor,
            Job.Status.ACCEPTED => StatusAtBayColor,
            Job.Status.FINISHED => StatusReadyCollectColor,
            Job.Status.COLLECTED or Job.Status.DONE => StatusFinishedColor,
            Job.Status.EXPIRED => StatusRejectedColor,
            _ => StatusNewColor
        };
    }

    // --- Harmony Patches ---

    [HarmonyPatch(typeof(EmailApp), "Start")]
    private static class EmailAppStartPatch
    {
        private static void Postfix(EmailApp __instance)
        {
            EnsureTabBar(__instance);
            ApplyTabFilterAndLayout(__instance, scrollToTop: true);
        }
    }

    [HarmonyPatch(typeof(EmailApp), "Layout")]
    private static class EmailAppLayoutPatch
    {
        private static void Postfix(EmailApp __instance)
        {
            ApplyTabFilterAndLayout(__instance);
        }
    }

    [HarmonyPatch(typeof(EmailApp), nameof(EmailApp.UpdateStatus))]
    private static class EmailAppUpdateStatusPatch
    {
        private static void Postfix(EmailApp __instance)
        {
            UpdateTabLabels(__instance);
            if (AppStates.TryGetValue(__instance, out EmailAppState state) && state.ActiveTabSelected)
            {
                ApplyTabFilterAndLayout(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(EmailPane), nameof(EmailPane.Set))]
    private static class EmailPaneSetPatch
    {
        private static void Postfix(EmailPane __instance)
        {
            RebuildShoppingListPanel(__instance);
        }
    }

    [HarmonyPatch(typeof(EmailPane), nameof(EmailPane.UpdateStatus))]
    private static class EmailPaneUpdateStatusPatch
    {
        private static void Postfix(EmailPane __instance)
        {
            RebuildShoppingListPanel(__instance);
        }
    }

    [HarmonyPatch(typeof(EmailJobDetails), nameof(EmailJobDetails.UpdateStatus))]
    private static class EmailJobDetailsUpdateStatusPatch
    {
        private static void Postfix(EmailJobDetails __instance)
        {
            ApplyObjectivePartHyperlinks(__instance);
        }
    }

    [HarmonyPatch(typeof(EmailRowBase), nameof(EmailRowBase.SetEmail))]
    private static class EmailRowSetEmailPatch
    {
        private static void Postfix(EmailRowBase __instance)
        {
            ApplyJobStatusColor(__instance);
        }
    }

    [HarmonyPatch(typeof(EmailRowBase), nameof(EmailRowBase.UpdateStatus))]
    private static class EmailRowUpdateStatusPatch
    {
        private static void Postfix(EmailRowBase __instance)
        {
            ApplyJobStatusColor(__instance);
        }
    }
}
