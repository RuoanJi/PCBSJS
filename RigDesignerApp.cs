using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PCBSJS;

public class RigDesignerApp : MonoBehaviour
{
    private static readonly Color BgDark = new(0.11f, 0.14f, 0.19f, 1f);
    private static readonly Color PanelBg = new(0.16f, 0.20f, 0.27f, 1f);
    private static readonly Color RowEven = new(0.14f, 0.18f, 0.24f, 1f);
    private static readonly Color RowOdd = new(0.17f, 0.21f, 0.28f, 1f);
    private static readonly Color HeaderBlue = new(0.12f, 0.36f, 0.62f, 1f);
    private static readonly Color ActiveBtn = new(0.16f, 0.52f, 0.85f, 1f);
    private static readonly Color InactiveBtn = new(0.24f, 0.29f, 0.38f, 1f);
    private static readonly Color ActionGreen = new(0.18f, 0.56f, 0.32f, 1f);
    private static readonly Color UsedBadgeColor = new(0.16f, 0.52f, 0.30f, 1f);
    private static readonly Color NewBadgeColor = new(0.22f, 0.44f, 0.72f, 1f);
    private static readonly Color PinBadgeColor = new(0.68f, 0.44f, 0.12f, 1f);
    private static readonly Color MutedText = new(0.72f, 0.78f, 0.86f, 1f);
    private static readonly Color AccentGold = new(1f, 0.84f, 0.35f, 1f);
    private static readonly Color ProfitGreen = new(0.45f, 0.95f, 0.55f, 1f);
    private static readonly Color WarnRed = new(1f, 0.48f, 0.48f, 1f);

    private sealed class RigBuildSession
    {
        public int SessionId; // >0 = JobId, <0 = Free Build (-1, -2, ...)
        public RigDesignRequest Request;
        public RigDesignResult Result;
    }

    private static readonly Dictionary<int, RigBuildSession> Sessions = new();
    private static readonly List<int> SessionOrder = new();
    private static int _activeSessionId = ShoppingListStore.RigBuildReservationId;

    private RigDesignRequest _request = new();
    private RigDesignResult _result;
    private bool _builtUi;
    private Font _font;

    // Tab UI
    private enum RigTab { Designer, Configuration }
    private RigTab _activeTab = RigTab.Designer;
    private Button _btnTabDesigner;
    private Button _btnTabConfig;
    private Text _txtTabPrefCaseBadge;
    private GameObject _designerContainer;
    private Transform _sessionsBarContent;
    private GameObject _configContainer;
    private Text _txtPreferredCaseInfo;
    private Button _btnClearPreferredCase;
    private bool _pickerSelectingPreferredCase;

    // UI references
    private Button _btnMinCost;
    private Button _btnMaxBudget;
    private Button _btnPCBay;
    private Button _btnDualGpuToggle;
    private Button _btnOwnedToggle;
    private Button _btnUnpinAll;
    private InputField _inputTargetScore;
    private InputField _inputBudget;
    private bool _syncingInputs;
    private GameObject _jobBadgeGroup;
    private Text _txtJobBadge;
    private Button _btnProgramBadge;
    private Button _btnBrandBadge;
    private Text _txtSpecScore;
    private Text _txtSpecCost;
    private Text _txtSpecPower;
    private Text _txtPCBayBid;
    private Text _txtPCBayMarket;
    private Text _txtPCBayProfit;
    private Text _txtStatus;
    private Transform _listContent;
    private Text _txtCartBtnLabel;

    // Part Picker overlay UI
    private enum PickerSourceFilter { All, Owned, Shop }
    private GameObject _pickerOverlay;
    private Text _pickerTitle;
    private Button _pickerUnpinBtn;
    private Button _pickerFilterAll;
    private Button _pickerFilterOwned;
    private Button _pickerFilterShop;
    private Button _pickerCompatBtn;
    private InputField _pickerSearchInput;
    private Transform _pickerBrandContent;
    private GameObject _pickerSpecBar;
    private Transform _pickerSpecContent;
    private Button _pickerClearFiltersBtn;
    private Transform _pickerListContent;
    private Text _pickerCountText;
    private RigSlotKind _pickerSlot;
    private PickerSourceFilter _pickerSource = PickerSourceFilter.All;
    private bool _pickerCompatOnly = true;
    private string _pickerBrand = "";
    private string _pickerSearch = "";
    private List<PickerCandidate> _pickerCandidates = new();
    private List<PickerFacet> _pickerFacets = new();
    private readonly Dictionary<string, string> _pickerSelectedFacets = new();

    private static RigDesignRequest _pendingRequest;

    public static void SetPendingRequest(RigDesignRequest req)
    {
        _pendingRequest = req;
    }

    public static void ClearSessions()
    {
        Sessions.Clear();
        SessionOrder.Clear();
        _activeSessionId = ShoppingListStore.RigBuildReservationId;
        _pendingRequest = null;
    }

    private static void PruneInactiveJobSessions()
    {
        for (int i = SessionOrder.Count - 1; i >= 0; i--)
        {
            int id = SessionOrder[i];
            if (id > 0 && !ShoppingListStore.IsActiveJob(ShoppingListStore.FindJobById(id)))
            {
                SessionOrder.RemoveAt(i);
                Sessions.Remove(id);
            }
        }
    }

    private static RigBuildSession EnsureActiveSession()
    {
        PruneInactiveJobSessions();
        if (Sessions.Count == 0)
        {
            List<int> committedFreeIds = ShoppingListStore.GetCommittedRigBuildIds();
            if (committedFreeIds.Count > 0)
            {
                foreach (int id in committedFreeIds)
                {
                    CreateFreeBuildSessionWithId(id);
                }
                _activeSessionId = SessionOrder[0];
                ShoppingListStore.ActiveBuildFocusId = _activeSessionId;
                return Sessions[_activeSessionId];
            }
            return CreateFreeBuildSession();
        }
        if (!Sessions.TryGetValue(_activeSessionId, out RigBuildSession active))
        {
            _activeSessionId = SessionOrder[0];
            active = Sessions[_activeSessionId];
        }
        return active;
    }

    private static RigBuildSession CreateFreeBuildSessionWithId(int id)
    {
        RigDesignRequest req = new RigDesignRequest { SessionId = id };
        RigBuildSession session = new RigBuildSession
        {
            SessionId = id,
            Request = req,
            Result = null
        };
        Sessions[id] = session;
        if (!SessionOrder.Contains(id))
        {
            SessionOrder.Add(id);
        }
        _activeSessionId = id;
        ShoppingListStore.ActiveBuildFocusId = id;
        return session;
    }

    private static RigBuildSession CreateFreeBuildSession()
    {
        int id = ShoppingListStore.RigBuildReservationId;
        while (Sessions.ContainsKey(id) || ShoppingListStore.HasCommittedItemsForBuild(id))
        {
            id--;
        }
        return CreateFreeBuildSessionWithId(id);
    }

    private static RigBuildSession OpenOrActivateSessionForRequest(RigDesignRequest req)
    {
        PruneInactiveJobSessions();
        if (req != null && req.LinkedJobId.HasValue && req.LinkedJobId.Value > 0)
        {
            int jobId = req.LinkedJobId.Value;
            if (Sessions.TryGetValue(jobId, out RigBuildSession existing))
            {
                _activeSessionId = jobId;
                ShoppingListStore.ActiveBuildFocusId = jobId;
                return existing;
            }
            req.SessionId = jobId;
            RigBuildSession created = new RigBuildSession
            {
                SessionId = jobId,
                Request = req,
                Result = null
            };
            Sessions[jobId] = created;
            SessionOrder.Add(jobId);
            _activeSessionId = jobId;
            ShoppingListStore.ActiveBuildFocusId = jobId;
            return created;
        }

        // Non-job open: reuse an existing active session if present, otherwise create default Free Build
        if (Sessions.Count > 0)
        {
            RigBuildSession active = EnsureActiveSession();
            ShoppingListStore.ActiveBuildFocusId = active.SessionId;
            return active;
        }

        return CreateFreeBuildSession();
    }

    private static Dictionary<string, int> BuildSoftReservedOwnedParts(int excludeSessionId)
    {
        Dictionary<string, int> soft = new();
        foreach (KeyValuePair<int, RigBuildSession> kv in Sessions)
        {
            RigBuildSession s = kv.Value;
            if (s == null || s.SessionId == excludeSessionId || s.Result == null || !s.Result.Success)
            {
                continue;
            }

            Dictionary<string, int> sessionOwned = new();
            foreach (RigPartChoice choice in s.Result.AllCoreChoices())
            {
                if (choice?.Part != null && choice.IsOwned)
                {
                    int qty = Math.Max(1, choice.Quantity);
                    sessionOwned.TryGetValue(choice.Part.m_id, out int cur);
                    sessionOwned[choice.Part.m_id] = cur + qty;
                }
            }
            if (s.Result.StuffedParts != null)
            {
                foreach (StuffedPartRecommendation rec in s.Result.StuffedParts)
                {
                    if (rec?.Part != null && rec.Quantity > 0)
                    {
                        sessionOwned.TryGetValue(rec.Part.m_id, out int cur);
                        sessionOwned[rec.Part.m_id] = cur + rec.Quantity;
                    }
                }
            }

            foreach (KeyValuePair<string, int> pkv in sessionOwned)
            {
                // Avoid double-subtracting parts already hard-reserved in ShoppingListStore for that session
                int hardReserved = ShoppingListStore.GetReservedOwnedQuantityForPart(s.SessionId, pkv.Key);
                int extraSoft = Math.Max(0, pkv.Value - hardReserved);
                if (extraSoft > 0)
                {
                    soft.TryGetValue(pkv.Key, out int cur);
                    soft[pkv.Key] = cur + extraSoft;
                }
            }
        }
        return soft;
    }

    private void Start()
    {
        BuildUiIfNeeded();
        ShoppingListStore.OnChanged -= OnExternalStoreChanged;
        ShoppingListStore.OnChanged += OnExternalStoreChanged;

        RigDesignRequest pending = _pendingRequest;
        _pendingRequest = null;

        RigBuildSession session = pending != null
            ? OpenOrActivateSessionForRequest(pending)
            : EnsureActiveSession();

        ActivateSessionInUi(session, forceSolveIfEmpty: true);
    }

    private void OnDestroy()
    {
        ShoppingListStore.OnChanged -= OnExternalStoreChanged;
    }

    private void OnExternalStoreChanged()
    {
        if (this != null && gameObject != null && gameObject.activeInHierarchy && _result != null)
        {
            RefreshAllUi();
        }
    }

    public void ApplyRequestAndSolve(RigDesignRequest req)
    {
        if (req == null) return;
        BuildUiIfNeeded();
        SetActiveTab(RigTab.Designer);
        RigBuildSession session = OpenOrActivateSessionForRequest(req);
        ActivateSessionInUi(session, forceSolveIfEmpty: true);
    }

    private void ActivateSessionInUi(RigBuildSession session, bool forceSolveIfEmpty)
    {
        if (session == null) return;
        _activeSessionId = session.SessionId;
        _request = session.Request;
        _result = session.Result;
        ShoppingListStore.ActiveBuildFocusId = session.SessionId;

        if (_result == null && forceSolveIfEmpty)
        {
            RunSolve();
        }
        else
        {
            RefreshAllUi();
        }
    }

    private void CloseSessionById(int sessionId)
    {
        int idx = SessionOrder.IndexOf(sessionId);
        SessionOrder.Remove(sessionId);
        Sessions.Remove(sessionId);

        if (ShoppingListStore.IsRigBuildId(sessionId))
        {
            ShoppingListStore.ClearRigBuildReservations(sessionId);
        }

        if (Sessions.Count == 0)
        {
            RigBuildSession fresh = CreateFreeBuildSession();
            ActivateSessionInUi(fresh, forceSolveIfEmpty: true);
            return;
        }

        if (_activeSessionId == sessionId)
        {
            int nextIdx = Mathf.Clamp(idx, 0, SessionOrder.Count - 1);
            ActivateSessionInUi(Sessions[SessionOrder[nextIdx]], forceSolveIfEmpty: true);
        }
        else
        {
            RefreshAllUi();
        }
    }

    private void BuildUiIfNeeded()
    {
        if (_builtUi) return;
        _builtUi = true;

        _font = UiHelper.GetFont(transform);

        RectTransform rootRt = GetComponent<RectTransform>();
        if (rootRt == null) rootRt = gameObject.AddComponent<RectTransform>();
        rootRt.anchorMin = Vector2.zero;
        rootRt.anchorMax = Vector2.one;
        rootRt.offsetMin = Vector2.zero;
        rootRt.offsetMax = Vector2.zero;

        Image rootImg = GetComponent<Image>();
        if (rootImg == null) rootImg = gameObject.AddComponent<Image>();
        rootImg.color = BgDark;

        VerticalLayoutGroup rootVlg = gameObject.AddComponent<VerticalLayoutGroup>();
        rootVlg.padding = new RectOffset(6, 6, 6, 6);
        rootVlg.spacing = 5f;
        rootVlg.childControlWidth = true;
        rootVlg.childControlHeight = true;
        rootVlg.childForceExpandWidth = true;
        rootVlg.childForceExpandHeight = false;

        BuildTabBar();

        _designerContainer = UiHelper.CreateUIObject("DesignerTabContent", transform, trackForCleanup: false);
        LayoutElement desLe = _designerContainer.AddComponent<LayoutElement>();
        desLe.flexibleHeight = 1f;
        VerticalLayoutGroup desVlg = _designerContainer.AddComponent<VerticalLayoutGroup>();
        desVlg.spacing = 5f;
        desVlg.childControlWidth = true;
        desVlg.childControlHeight = true;
        desVlg.childForceExpandWidth = true;
        desVlg.childForceExpandHeight = false;

        BuildSessionsBar(_designerContainer.transform);
        BuildModeBar(_designerContainer.transform);
        BuildParamsBar(_designerContainer.transform);
        BuildSummaryCards(_designerContainer.transform);
        BuildScrollArea(_designerContainer.transform);
        BuildFooterBar(_designerContainer.transform);

        BuildConfigTab();
        BuildPartPickerOverlay();
        SetActiveTab(RigTab.Designer);
    }

    private void BuildTabBar()
    {
        GameObject bar = CreateRow("TabBar", transform, 28f, PanelBg, 6);
        HorizontalLayoutGroup hlg = bar.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;

        _btnTabDesigner = MakeSmallButton(bar.transform, "Rig Designer", 112f, () => SetActiveTab(RigTab.Designer));
        _btnTabConfig = MakeSmallButton(bar.transform, "Configuration", 112f, () => SetActiveTab(RigTab.Configuration));

        GameObject spacer = UiHelper.CreateUIObject("TabSpacer", bar.transform, trackForCleanup: false);
        spacer.AddComponent<LayoutElement>().flexibleWidth = 1f;

        _txtTabPrefCaseBadge = UiHelper.CreateText("PrefCaseBadge", bar.transform, "", 11, MutedText, TextAnchor.MiddleRight, FontStyle.Italic, _font, track: false);
        _txtTabPrefCaseBadge.gameObject.AddComponent<LayoutElement>().preferredWidth = 340f;
    }

    private void SetActiveTab(RigTab tab)
    {
        _activeTab = tab;
        if (_designerContainer != null) _designerContainer.SetActive(tab == RigTab.Designer);
        if (_configContainer != null) _configContainer.SetActive(tab == RigTab.Configuration);
        SetButtonColor(_btnTabDesigner, tab == RigTab.Designer ? ActiveBtn : InactiveBtn);
        SetButtonColor(_btnTabConfig, tab == RigTab.Configuration ? ActiveBtn : InactiveBtn);
        RefreshConfigTabUi();
    }

    private void BuildConfigTab()
    {
        _configContainer = UiHelper.CreateUIObject("ConfigTabContent", transform, trackForCleanup: false);
        LayoutElement cfgLe = _configContainer.AddComponent<LayoutElement>();
        cfgLe.flexibleHeight = 1f;

        VerticalLayoutGroup cfgVlg = _configContainer.AddComponent<VerticalLayoutGroup>();
        cfgVlg.spacing = 8f;
        cfgVlg.padding = new RectOffset(4, 4, 4, 4);
        cfgVlg.childControlWidth = true;
        cfgVlg.childControlHeight = true;
        cfgVlg.childForceExpandWidth = true;
        cfgVlg.childForceExpandHeight = false;

        // Preferred Case Card
        GameObject card = UiHelper.CreateUIObject("PreferredCaseCard", _configContainer.transform, trackForCleanup: false);
        UiHelper.AddImage(card, PanelBg);
        VerticalLayoutGroup cardVlg = card.AddComponent<VerticalLayoutGroup>();
        cardVlg.padding = new RectOffset(12, 12, 10, 10);
        cardVlg.spacing = 8f;
        cardVlg.childControlWidth = true;
        cardVlg.childControlHeight = true;
        cardVlg.childForceExpandWidth = true;
        cardVlg.childForceExpandHeight = false;

        Text hdr = UiHelper.CreateText("Hdr", card.transform, "PREFERRED CASE", 12, AccentGold, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        hdr.gameObject.AddComponent<LayoutElement>().preferredHeight = 18f;

        _txtPreferredCaseInfo = UiHelper.CreateText("PrefCaseInfo", card.transform, "", 12, Color.white, TextAnchor.MiddleLeft, FontStyle.Normal, _font, track: false);
        _txtPreferredCaseInfo.gameObject.AddComponent<LayoutElement>().preferredHeight = 36f;

        GameObject btnRow = CreateRow("PrefCaseButtons", card.transform, 28f, new Color(0f, 0f, 0f, 0f), 0);
        HorizontalLayoutGroup btnHlg = btnRow.GetComponent<HorizontalLayoutGroup>();
        btnHlg.spacing = 8f;

        Button chooseBtn = MakeSmallButton(btnRow.transform, "Choose Case...", 120f, OpenPreferredCasePicker);
        SetButtonColor(chooseBtn, ActiveBtn);

        Button resetBtn = MakeSmallButton(btnRow.transform, "Reset Default (Silent Base 600)", 200f, () =>
        {
            Plugin.PreferredCaseId = Plugin.DefaultPreferredCaseId;
            RefreshConfigTabUi();
            RunSolve();
        });
        SetButtonColor(resetBtn, UsedBadgeColor);

        _btnClearPreferredCase = MakeSmallButton(btnRow.transform, "Clear (Auto)", 100f, () =>
        {
            Plugin.PreferredCaseId = "";
            RefreshConfigTabUi();
            RunSolve();
        });
        SetButtonColor(_btnClearPreferredCase, PinBadgeColor);

        Text note = UiHelper.CreateText(
            "PrefCaseNote",
            card.transform,
            "When a preferred case is set, Min Cost and Max Budget builds will try to use it unless it is incompatible with the rig's motherboard, GPU, cooler, PSU, brand/budget requirements, or not yet unlocked. PCBay Profit mode ignores this setting so it can pick the highest-market case brand. Manually pinning a case overrides this setting.",
            11,
            MutedText,
            TextAnchor.UpperLeft,
            FontStyle.Italic,
            _font,
            track: false);
        note.gameObject.AddComponent<LayoutElement>().preferredHeight = 44f;

        GameObject filler = UiHelper.CreateUIObject("ConfigFiller", _configContainer.transform, trackForCleanup: false);
        filler.AddComponent<LayoutElement>().flexibleHeight = 1f;
    }

    private void RefreshConfigTabUi()
    {
        string prefId = Plugin.PreferredCaseId;
        PartDesc prefPart = !string.IsNullOrEmpty(prefId) ? PartsDatabase.GetDesc(prefId) : null;

        if (_txtPreferredCaseInfo != null)
        {
            if (string.IsNullOrEmpty(prefId))
            {
                _txtPreferredCaseInfo.text = "Auto (no preferred case — solver chooses freely)";
                _txtPreferredCaseInfo.color = MutedText;
            }
            else if (prefPart == null)
            {
                _txtPreferredCaseInfo.text = $"Configured ID '{prefId}' was not found in PartsDatabase.";
                _txtPreferredCaseInfo.color = WarnRed;
            }
            else
            {
                _txtPreferredCaseInfo.text = RigDesignerSolver.FormatCaseDetails(prefPart);
                _txtPreferredCaseInfo.color = Color.white;
            }
        }

        if (_btnClearPreferredCase != null)
        {
            _btnClearPreferredCase.gameObject.SetActive(!string.IsNullOrEmpty(prefId));
        }

        if (_txtTabPrefCaseBadge != null)
        {
            _txtTabPrefCaseBadge.text = prefPart != null
                ? $"Preferred Case: {prefPart.m_manufacturer} {prefPart.m_uiName}"
                : "Preferred Case: Auto";
        }
    }

    private void BuildSessionsBar(Transform parent)
    {
        GameObject bar = CreateRow("SessionsBar", parent, 28f, new Color(0.13f, 0.17f, 0.23f, 1f), 6);
        HorizontalLayoutGroup hlg = bar.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;

        Text lbl = UiHelper.CreateText("BuildsLbl", bar.transform, "Builds:", 12, MutedText, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        lbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 46f;

        GameObject listHolder = UiHelper.CreateUIObject("SessionsList", bar.transform, trackForCleanup: false);
        LayoutElement listLe = listHolder.AddComponent<LayoutElement>();
        listLe.flexibleWidth = 1f;
        listLe.preferredHeight = 24f;
        HorizontalLayoutGroup listHlg = listHolder.AddComponent<HorizontalLayoutGroup>();
        listHlg.spacing = 5f;
        listHlg.childAlignment = TextAnchor.MiddleLeft;
        listHlg.childControlWidth = true;
        listHlg.childControlHeight = true;
        listHlg.childForceExpandWidth = false;
        listHlg.childForceExpandHeight = false;
        _sessionsBarContent = listHolder.transform;

        Button addFreeBtn = MakeSmallButton(bar.transform, "+ Free Build", 92f, () =>
        {
            RigBuildSession created = CreateFreeBuildSession();
            ActivateSessionInUi(created, forceSolveIfEmpty: true);
        });
        SetButtonColor(addFreeBtn, UsedBadgeColor);
    }

    private void RefreshSessionsBar()
    {
        if (_sessionsBarContent == null) return;
        PruneInactiveJobSessions();

        for (int i = _sessionsBarContent.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(_sessionsBarContent.GetChild(i).gameObject);
        }

        foreach (int id in SessionOrder)
        {
            if (!Sessions.TryGetValue(id, out RigBuildSession s) || s == null)
            {
                continue;
            }

            bool isActive = id == _activeSessionId;
            bool isCommitted = ShoppingListStore.HasCommittedItemsForBuild(id);

            string baseName;
            if (id > 0)
            {
                string budgetTag = s.Request != null && s.Request.MaxBudget > 0 ? $" (${s.Request.MaxBudget})" : "";
                baseName = $"Job #{id}{budgetTag}";
            }
            else
            {
                baseName = id == ShoppingListStore.RigBuildReservationId ? "Free Build" : $"Free #{-id}";
            }

            string prefix = isActive ? "★ " : "";
            string suffix = isCommitted ? " ✓" : "";
            string label = $"{prefix}{baseName}{suffix}";

            GameObject pill = UiHelper.CreateUIObject("BuildTab_" + id, _sessionsBarContent, trackForCleanup: false);
            UiHelper.AddImage(pill, isActive ? ActiveBtn : InactiveBtn);
            HorizontalLayoutGroup pillHlg = pill.AddComponent<HorizontalLayoutGroup>();
            pillHlg.padding = new RectOffset(6, 3, 1, 1);
            pillHlg.spacing = 4f;
            pillHlg.childAlignment = TextAnchor.MiddleLeft;
            pillHlg.childControlWidth = true;
            pillHlg.childControlHeight = true;
            pillHlg.childForceExpandWidth = false;
            pillHlg.childForceExpandHeight = false;
            LayoutElement pillLe = pill.AddComponent<LayoutElement>();
            pillLe.preferredHeight = 22f;

            int capturedId = id;
            Button selectBtn = UiHelper.CreateButton("Sel_" + id, pill.transform, label, new Color(0f, 0f, 0f, 0f), Color.white, 11, () =>
            {
                if (Sessions.TryGetValue(capturedId, out RigBuildSession target))
                {
                    ActivateSessionInUi(target, forceSolveIfEmpty: true);
                }
            }, _font, track: false);
            LayoutElement selLe = selectBtn.gameObject.AddComponent<LayoutElement>();
            selLe.preferredWidth = Mathf.Clamp(label.Length * 7.2f + 8f, 76f, 165f);
            selLe.preferredHeight = 20f;

            if (SessionOrder.Count > 1 || id > 0)
            {
                Button closeBtn = UiHelper.CreateButton("Close_" + id, pill.transform, "×", new Color(0f, 0f, 0f, 0.25f), MutedText, 11, () =>
                {
                    CloseSessionById(capturedId);
                }, _font, track: false);
                LayoutElement closeLe = closeBtn.gameObject.AddComponent<LayoutElement>();
                closeLe.preferredWidth = 18f;
                closeLe.preferredHeight = 18f;
            }
        }
    }

    private void BuildModeBar(Transform parent)
    {
        GameObject bar = CreateRow("ModeBar", parent, 32f, HeaderBlue, 6);
        HorizontalLayoutGroup hlg = bar.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;

        Text title = UiHelper.CreateText("Title", bar.transform, "Mode:", 13, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        title.gameObject.AddComponent<LayoutElement>().preferredWidth = 46f;

        _btnMinCost = MakeBarButton(bar.transform, "Min Cost", 92f, () =>
        {
            _request.Mode = RigSolverMode.MinCost;
            RunSolve();
        });
        _btnMaxBudget = MakeBarButton(bar.transform, "Max Budget", 104f, () =>
        {
            _request.Mode = RigSolverMode.MaxBudget;
            if (!_request.LinkedJobId.HasValue && _request.MaxBudget <= 0)
            {
                _request.MaxBudget = 1500;
            }
            RunSolve();
        });
        _btnPCBay = MakeBarButton(bar.transform, "PCBay Profit", 108f, () =>
        {
            _request.Mode = RigSolverMode.MaxPCBayProfit;
            if (!_request.RequireAllNewParts)
            {
                _request.OwnedFilter = OwnedPartsFilter.PreferUsed;
            }
            if (!_request.LinkedJobId.HasValue)
            {
                _request.Target3DMark = CareerConstants.s_benchmarkForMaxBonus > 0 ? CareerConstants.s_benchmarkForMaxBonus : 10000;
            }
            RunSolve();
        });

        GameObject spacer = UiHelper.CreateUIObject("Spacer", bar.transform, trackForCleanup: false);
        spacer.AddComponent<LayoutElement>().flexibleWidth = 1f;

        _btnUnpinAll = MakeBarButton(bar.transform, "Unpin All", 78f, () =>
        {
            _request.PinnedSlots.Clear();
            RunSolve();
        });
        SetButtonColor(_btnUnpinAll, PinBadgeColor);
        _btnUnpinAll.gameObject.SetActive(false);

        _btnDualGpuToggle = MakeBarButton(bar.transform, "Dual GPU: ON", 108f, () =>
        {
            _request.AllowDualGpu = !_request.AllowDualGpu;
            RunSolve();
        });

        _btnOwnedToggle = MakeBarButton(bar.transform, "Prefer Used", 122f, () =>
        {
            _request.OwnedFilter = _request.OwnedFilter == OwnedPartsFilter.PreferUsed
                ? OwnedPartsFilter.NewOnly
                : OwnedPartsFilter.PreferUsed;
            RunSolve();
        });

        Button solveBtn = UiHelper.CreateButton("SolveBtn", bar.transform, "Solve", ActionGreen, Color.white, 13, () =>
        {
            ReadInputsIntoRequest();
            RunSolve();
        }, _font, track: false);
        LayoutElement solveLe = solveBtn.gameObject.AddComponent<LayoutElement>();
        solveLe.preferredWidth = 74f;
        solveLe.preferredHeight = 26f;
    }

    private void BuildParamsBar(Transform parent)
    {
        GameObject bar = CreateRow("ParamsBar", parent, 30f, PanelBg, 8);
        HorizontalLayoutGroup hlg = bar.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;

        // 3DMark input
        Text lblScore = UiHelper.CreateText("LblScore", bar.transform, "Target 3DMark:", 12, MutedText, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        lblScore.gameObject.AddComponent<LayoutElement>().preferredWidth = 96f;

        _inputTargetScore = CreateIntInputField(bar.transform, "InputScore", "Any (0)", 94f, AccentGold, val =>
        {
            if (_syncingInputs) return;
            _request.Target3DMark = ParseNonNegativeInt(val);
            RunSolve();
        });

        GameObject sep = UiHelper.CreateUIObject("Sep", bar.transform, trackForCleanup: false);
        sep.AddComponent<LayoutElement>().preferredWidth = 10f;

        // Budget input
        Text lblBudget = UiHelper.CreateText("LblBudget", bar.transform, "Budget ($):", 12, MutedText, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        lblBudget.gameObject.AddComponent<LayoutElement>().preferredWidth = 72f;

        _inputBudget = CreateIntInputField(bar.transform, "InputBudget", "Any (0)", 94f, Color.white, val =>
        {
            if (_syncingInputs) return;
            _request.MaxBudget = ParseNonNegativeInt(val);
            RunSolve();
        });

        GameObject flex = UiHelper.CreateUIObject("Flex", bar.transform, trackForCleanup: false);
        flex.AddComponent<LayoutElement>().flexibleWidth = 1f;

        // Required game/program spec badge (from CanPlayObjective, clickable to clear)
        _btnProgramBadge = MakeSmallButton(bar.transform, "Game: —", 160f, () =>
        {
            _request.RequiredProgramLabel = null;
            _request.MinRamGb = 0;
            _request.MinStorageGb = 0;
            _request.MinVramGb = 0;
            _request.MinCpuTest = 0f;
            _request.MinGpuTest1 = 0f;
            RunSolve();
        });
        SetButtonColor(_btnProgramBadge, UsedBadgeColor);
        _btnProgramBadge.gameObject.SetActive(false);

        // Required brand badge (from UseBrandObjective, clickable to clear)
        _btnBrandBadge = MakeSmallButton(bar.transform, "Brand: —", 118f, () =>
        {
            _request.RequiredBrand = null;
            _request.RequiredBrandCount = 0;
            RunSolve();
        });
        SetButtonColor(_btnBrandBadge, PinBadgeColor);
        _btnBrandBadge.gameObject.SetActive(false);

        // Inline job link badge (keeps upper section compact)
        _jobBadgeGroup = UiHelper.CreateUIObject("JobBadgeGroup", bar.transform, trackForCleanup: false);
        HorizontalLayoutGroup jbHlg = _jobBadgeGroup.AddComponent<HorizontalLayoutGroup>();
        jbHlg.spacing = 6f;
        jbHlg.childAlignment = TextAnchor.MiddleRight;
        jbHlg.childControlWidth = true;
        jbHlg.childControlHeight = true;
        jbHlg.childForceExpandWidth = false;
        jbHlg.childForceExpandHeight = false;

        _txtJobBadge = UiHelper.CreateText("JobBadgeText", _jobBadgeGroup.transform, "", 12, AccentGold, TextAnchor.MiddleRight, FontStyle.Bold, _font, track: false);
        _txtJobBadge.gameObject.AddComponent<LayoutElement>().preferredWidth = 110f;

        MakeSmallButton(_jobBadgeGroup.transform, "Unlink", 54f, () =>
        {
            _request.LinkedJobId = null;
            _request.LinkedJobLabel = null;
            RefreshHeaderControls();
        });
        _jobBadgeGroup.SetActive(false);
    }

    private InputField CreateIntInputField(Transform parent, string name, string placeholderText, float width, Color textColor, UnityEngine.Events.UnityAction<string> onEndEdit)
    {
        GameObject go = UiHelper.CreateUIObject(name, parent, trackForCleanup: false);
        Image bg = UiHelper.AddImage(go, new Color(0.08f, 0.10f, 0.14f, 1f));
        LayoutElement le = go.AddComponent<LayoutElement>();
        le.preferredWidth = width;
        le.preferredHeight = 26f;

        Text placeholder = UiHelper.CreateText("Placeholder", go.transform, placeholderText, 13, new Color(0.50f, 0.56f, 0.65f, 1f), TextAnchor.MiddleLeft, FontStyle.Italic, _font, track: false);
        placeholder.rectTransform.anchorMin = Vector2.zero;
        placeholder.rectTransform.anchorMax = Vector2.one;
        placeholder.rectTransform.offsetMin = new Vector2(8f, 2f);
        placeholder.rectTransform.offsetMax = new Vector2(-8f, -2f);

        Text textComp = UiHelper.CreateText("Text", go.transform, "", 13, textColor, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        textComp.supportRichText = false;
        textComp.rectTransform.anchorMin = Vector2.zero;
        textComp.rectTransform.anchorMax = Vector2.one;
        textComp.rectTransform.offsetMin = new Vector2(8f, 2f);
        textComp.rectTransform.offsetMax = new Vector2(-8f, -2f);

        InputField input = go.AddComponent<InputField>();
        input.targetGraphic = bg;
        input.textComponent = textComp;
        input.placeholder = placeholder;
        input.contentType = InputField.ContentType.IntegerNumber;
        input.characterLimit = 7;
        input.caretColor = Color.white;
        input.selectionColor = new Color(0.20f, 0.50f, 0.85f, 0.45f);
        if (onEndEdit != null)
        {
            input.onEndEdit.AddListener(onEndEdit);
        }

        return input;
    }

    private static int ParseNonNegativeInt(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return 0;
        return int.TryParse(raw.Trim(), out int v) && v > 0 ? v : 0;
    }

    private void ReadInputsIntoRequest()
    {
        if (_inputTargetScore != null)
        {
            _request.Target3DMark = ParseNonNegativeInt(_inputTargetScore.text);
        }
        if (_inputBudget != null)
        {
            _request.MaxBudget = ParseNonNegativeInt(_inputBudget.text);
        }
    }

    private void BuildSummaryCards(Transform parent)
    {
        GameObject row = UiHelper.CreateUIObject("SummaryCards", parent, trackForCleanup: false);
        LayoutElement rowLe = row.AddComponent<LayoutElement>();
        rowLe.minHeight = 68f;
        rowLe.preferredHeight = 68f;
        rowLe.flexibleHeight = 0f;

        HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = true;
        hlg.childForceExpandHeight = true;

        // Left card: 3DMark & Build Specs
        GameObject leftCard = CreateSummaryCard("SpecsCard", row.transform, "BUILD & 3DMARK", AccentGold);
        _txtSpecScore = UiHelper.CreateText("SpecScore", leftCard.transform, "3DMark: —", 12, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        _txtSpecCost = UiHelper.CreateText("SpecCost", leftCard.transform, "Total Cost: —", 12, AccentGold, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        _txtSpecPower = UiHelper.CreateText("SpecPower", leftCard.transform, "Invoice & Parts: —", 11, MutedText, TextAnchor.MiddleLeft, FontStyle.Normal, _font, track: false);

        // Right card: PCBay Forecast
        GameObject rightCard = CreateSummaryCard("PCBayCard", row.transform, "PCBAY VALUATION", ProfitGreen);
        _txtPCBayBid = UiHelper.CreateText("PCBayBid", rightCard.transform, "Est. Bid: —", 12, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        _txtPCBayMarket = UiHelper.CreateText("PCBayMarket", rightCard.transform, "Case Market: —", 11, MutedText, TextAnchor.MiddleLeft, FontStyle.Normal, _font, track: false);
        _txtPCBayProfit = UiHelper.CreateText("PCBayProfit", rightCard.transform, "Est. Net Profit: —", 12, ProfitGreen, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
    }

    private GameObject CreateSummaryCard(string name, Transform parent, string headerTitle, Color headerColor)
    {
        GameObject card = UiHelper.CreateUIObject(name, parent, trackForCleanup: false);
        UiHelper.AddImage(card, PanelBg);
        LayoutElement le = card.AddComponent<LayoutElement>();
        le.flexibleWidth = 1f;

        VerticalLayoutGroup vlg = card.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(8, 8, 4, 4);
        vlg.spacing = 1f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = true;

        Text hdr = UiHelper.CreateText("Header", card.transform, headerTitle, 10, headerColor, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        LayoutElement hdrLe = hdr.gameObject.AddComponent<LayoutElement>();
        hdrLe.preferredHeight = 13f;
        hdrLe.flexibleHeight = 0f;

        return card;
    }

    private void BuildScrollArea(Transform parent)
    {
        GameObject scrollGo = UiHelper.CreateUIObject("RigScrollView", parent, trackForCleanup: false);
        UiHelper.AddImage(scrollGo, new Color(0.09f, 0.12f, 0.16f, 1f));
        LayoutElement scrollLe = scrollGo.AddComponent<LayoutElement>();
        scrollLe.flexibleHeight = 1f;
        scrollLe.minHeight = 180f;

        ScrollRect scroll = scrollGo.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 28f;

        GameObject viewport = UiHelper.CreateUIObject("Viewport", scrollGo.transform, trackForCleanup: false);
        RectTransform vpRt = viewport.GetComponent<RectTransform>();
        vpRt.anchorMin = Vector2.zero;
        vpRt.anchorMax = Vector2.one;
        vpRt.offsetMin = Vector2.zero;
        vpRt.offsetMax = Vector2.zero;
        viewport.AddComponent<RectMask2D>();
        UiHelper.AddImage(viewport, new Color(0f, 0f, 0f, 0.01f));

        GameObject content = UiHelper.CreateUIObject("Content", viewport.transform, trackForCleanup: false);
        RectTransform contentRt = content.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0f, 1f);
        contentRt.anchorMax = new Vector2(1f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.offsetMin = Vector2.zero;
        contentRt.offsetMax = Vector2.zero;

        VerticalLayoutGroup vlg = content.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(4, 4, 4, 4);
        vlg.spacing = 3f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        ContentSizeFitter csf = content.AddComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scroll.viewport = vpRt;
        scroll.content = contentRt;
        _listContent = content.transform;
    }

    private void BuildFooterBar(Transform parent)
    {
        GameObject bar = CreateRow("FooterBar", parent, 36f, PanelBg, 6);
        HorizontalLayoutGroup hlg = bar.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 8f;

        _txtStatus = UiHelper.CreateText("Status", bar.transform, "", 12, MutedText, TextAnchor.MiddleLeft, FontStyle.Italic, _font, track: false);
        _txtStatus.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

        Button tagAllBtn = UiHelper.CreateButton("TagAllUsedBtn", bar.transform, "Tag All Owned", UsedBadgeColor, Color.white, 12, OnTagAllUsed, _font, track: false);
        LayoutElement tagAllLe = tagAllBtn.gameObject.AddComponent<LayoutElement>();
        tagAllLe.preferredWidth = 100f;
        tagAllLe.preferredHeight = 28f;

        Button cartBtn = UiHelper.CreateButton("AddCartBtn", bar.transform, "Add Missing to Cart", ActionGreen, Color.white, 13, OnAddMissingToCart, _font, track: false);
        LayoutElement cartLe = cartBtn.gameObject.AddComponent<LayoutElement>();
        cartLe.preferredWidth = 190f;
        cartLe.preferredHeight = 28f;
        _txtCartBtnLabel = cartBtn.GetComponentInChildren<Text>();

        Button shopBtn = UiHelper.CreateButton("OpenShopBtn", bar.transform, "Open Shop →", ActiveBtn, Color.white, 13, OnOpenShop, _font, track: false);
        LayoutElement shopLe = shopBtn.gameObject.AddComponent<LayoutElement>();
        shopLe.preferredWidth = 104f;
        shopLe.preferredHeight = 28f;
    }

    private void RunSolve()
    {
        _request.SessionId = _activeSessionId;
        _request.SoftReservedOwnedParts = BuildSoftReservedOwnedParts(_activeSessionId);
        _result = RigDesignerSolver.Solve(_request);
        if (Sessions.TryGetValue(_activeSessionId, out RigBuildSession active))
        {
            active.Request = _request;
            active.Result = _result;
        }
        RefreshAllUi();
    }

    private void RefreshHeaderControls()
    {
        RefreshSessionsBar();
        SetButtonColor(_btnMinCost, _request.Mode == RigSolverMode.MinCost ? ActiveBtn : InactiveBtn);
        SetButtonColor(_btnMaxBudget, _request.Mode == RigSolverMode.MaxBudget ? ActiveBtn : InactiveBtn);
        SetButtonColor(_btnPCBay, _request.Mode == RigSolverMode.MaxPCBayProfit ? ActiveBtn : InactiveBtn);

        if (_btnDualGpuToggle != null)
        {
            SetButtonColor(_btnDualGpuToggle, _request.AllowDualGpu ? ActiveBtn : InactiveBtn);
            Text dt = _btnDualGpuToggle.GetComponentInChildren<Text>();
            if (dt != null) dt.text = _request.AllowDualGpu ? "Dual GPU: ON" : "Dual GPU: OFF";
        }

        if (_btnOwnedToggle != null)
        {
            bool preferUsed = _request.OwnedFilter == OwnedPartsFilter.PreferUsed;
            SetButtonColor(_btnOwnedToggle, preferUsed ? UsedBadgeColor : ActiveBtn);
            Text t = _btnOwnedToggle.GetComponentInChildren<Text>();
            if (t != null)
            {
                t.text = preferUsed ? "Prefer Used" : "New Only";
            }
        }

        if (_btnUnpinAll != null)
        {
            int pinCount = _request.PinnedSlots?.Count ?? 0;
            _btnUnpinAll.gameObject.SetActive(pinCount > 0);
            Text pt = _btnUnpinAll.GetComponentInChildren<Text>();
            if (pt != null) pt.text = $"Unpin ({pinCount})";
        }

        _syncingInputs = true;
        if (_inputTargetScore != null)
        {
            _inputTargetScore.text = _request.Target3DMark > 0 ? _request.Target3DMark.ToString() : "";
        }

        if (_inputBudget != null)
        {
            _inputBudget.text = _request.MaxBudget > 0 ? _request.MaxBudget.ToString() : "";
        }
        _syncingInputs = false;

        if (_btnProgramBadge != null)
        {
            bool hasProg = !string.IsNullOrEmpty(_request.RequiredProgramLabel);
            _btnProgramBadge.gameObject.SetActive(hasProg);
            if (hasProg)
            {
                Text pt = _btnProgramBadge.GetComponentInChildren<Text>();
                if (pt != null)
                {
                    pt.text = $"{_request.RequiredProgramLabel} ✕";
                }
            }
        }

        if (_btnBrandBadge != null)
        {
            bool hasBrand = !string.IsNullOrEmpty(_request.RequiredBrand) && _request.RequiredBrandCount > 0;
            _btnBrandBadge.gameObject.SetActive(hasBrand);
            if (hasBrand)
            {
                Text bt = _btnBrandBadge.GetComponentInChildren<Text>();
                if (bt != null)
                {
                    bt.text = _request.RequiredBrandCount > 1
                        ? $"Brand: {_request.RequiredBrand} ({_request.RequiredBrandCount}+) ✕"
                        : $"Brand: {_request.RequiredBrand} ✕";
                }
            }
        }

        if (_jobBadgeGroup != null)
        {
            bool hasJob = _request.LinkedJobId.HasValue;
            _jobBadgeGroup.SetActive(hasJob);
            if (hasJob && _txtJobBadge != null)
            {
                _txtJobBadge.text = $"Linked: {_request.LinkedJobLabel ?? ("Job #" + _request.LinkedJobId.Value)}";
            }
        }
    }

    private void RefreshAllUi()
    {
        RefreshHeaderControls();
        RefreshConfigTabUi();

        if (_listContent == null) return;
        for (int i = _listContent.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(_listContent.GetChild(i).gameObject);
        }

        if (_result == null || !_result.Success)
        {
            _txtSpecScore.text = _result?.StatusMessage ?? "No valid rig found.";
            _txtSpecScore.color = WarnRed;
            _txtSpecCost.text = "Try lowering 3DMark target, raising budget, or enabling owned parts.";
            _txtSpecPower.text = "";
            _txtPCBayBid.text = "Est. Bid: —";
            _txtPCBayMarket.text = "Case Market: —";
            _txtPCBayProfit.text = "Est. Net Profit: —";
            _txtPCBayProfit.color = MutedText;
            _txtStatus.text = "";
            if (_txtCartBtnLabel != null) _txtCartBtnLabel.text = "Add Missing to Cart";
            return;
        }

        _txtSpecScore.color = Color.white;
        string mgpuTag = _result.IsDualGpu ? $" [{_result.MultiGpuLabel}]" : "";
        _txtSpecScore.text = $"3DMark: {_result.Total3DMark}{mgpuTag}   (GPU {_result.GpuScore} / CPU {_result.CpuScore})   •   {_result.EstimatedWattage}W / {_result.PsuWattage}W";
        int ownedValue = _result.LooseOpportunityCost;
        int buyPrice = _result.OutOfPocketCost;
        int overallCost = ownedValue + buyPrice;
        _txtSpecCost.color = AccentGold;
        _txtSpecCost.text = $"Total Cost: ${overallCost}   (Owned Value ${ownedValue} + Buy ${buyPrice})";
        _txtSpecPower.text = $"Job Invoice: ${_result.InvoiceBudgetCost}   •   Parts: {_result.OwnedPartCount} Owned / {_result.NewPartCount} Buy";

        string profitSign = _result.EstimatedNetProfit >= 0 ? "+" : "-";
        _txtPCBayBid.text = $"Est. Bid: ${_result.MinFinalBid}–${_result.MaxFinalBid}   (Expected: ${_result.ExpectedFinalBid})";
        _txtPCBayMarket.text = $"D+{_result.ClosingDayOffset} Market: CASE {_result.CaseMarketPct:0}% × {_result.Case?.Part?.m_manufacturer ?? "?"} {_result.CaseMfrMarketPct:0}% = {_result.CombinedMarketMultiplier * 100f:0}%";
        _txtPCBayProfit.color = _result.EstimatedNetProfit >= 0 ? ProfitGreen : WarnRed;
        _txtPCBayProfit.text = $"Est. Net Profit: {profitSign}${Math.Abs(_result.EstimatedNetProfit)}   (Base Sell: ${_result.BaseResaleSum})";

        _txtStatus.text = _result.StatusMessage;
        if (!string.IsNullOrEmpty(_result.WarningMessage))
        {
            _txtStatus.color = _result.EstimatedNetProfit <= 0 ? WarnRed : AccentGold;
        }
        else
        {
            _txtStatus.color = _request.Mode == RigSolverMode.MaxPCBayProfit ? ProfitGreen : MutedText;
        }
        if (_txtCartBtnLabel != null)
        {
            RigDesignerSolver.GetMissingCartSummary(_result, GetTargetBuildId(), out int missingCount, out int missingCost);
            if (_result.NewPartCount == 0)
            {
                _txtCartBtnLabel.text = "All Parts Owned ($0)";
            }
            else if (missingCount == 0)
            {
                _txtCartBtnLabel.text = "All New in Cart ✓";
            }
            else
            {
                _txtCartBtnLabel.text = $"Add {missingCount} Missing (${missingCost})";
            }
        }

        RigSlotKind[] slots =
        {
            RigSlotKind.Case,
            RigSlotKind.Motherboard,
            RigSlotKind.Cpu,
            RigSlotKind.Gpu,
            RigSlotKind.Ram,
            RigSlotKind.Cooler,
            RigSlotKind.Psu,
            RigSlotKind.Storage
        };

        int rowIdx = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] == RigSlotKind.Gpu && _result.Gpu2 != null)
            {
                BuildSlotRow(RigSlotKind.Gpu, _result.Gpu, rowIdx++, slotLabelOverride: "GPU 1");
                bool sameGpuModelAndSource = _result.Gpu?.Part != null && _result.Gpu2?.Part != null &&
                    string.Equals(_result.Gpu.Part.m_id, _result.Gpu2.Part.m_id, StringComparison.OrdinalIgnoreCase) &&
                    _result.Gpu.IsOwned == _result.Gpu2.IsOwned;
                BuildSlotRow(RigSlotKind.Gpu, _result.Gpu2, rowIdx++, slotLabelOverride: "GPU 2", allowPick: false,
                    samePartOffset: sameGpuModelAndSource ? Math.Max(1, _result.Gpu.Quantity) : 0);
            }
            else
            {
                BuildSlotRow(slots[i], _result.GetSlot(slots[i]), rowIdx++);
            }
        }

        if (_result.StuffedParts != null && _result.StuffedParts.Count > 0)
        {
            BuildStuffingHeader();
            for (int i = 0; i < _result.StuffedParts.Count; i++)
            {
                BuildStuffedRow(_result.StuffedParts[i], i);
            }
        }
    }

    private void BuildSlotRow(RigSlotKind slot, RigPartChoice choice, int index, string slotLabelOverride = null, bool allowPick = true, int samePartOffset = 0)
    {
        Color bg = index % 2 == 0 ? RowEven : RowOdd;
        string rowName = string.IsNullOrEmpty(slotLabelOverride) ? $"Slot_{slot}" : $"Slot_{slotLabelOverride}";
        GameObject row = CreateRow(rowName, _listContent, 28f, bg, 6);
        HorizontalLayoutGroup hlg = row.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;

        string labelText = !string.IsNullOrEmpty(slotLabelOverride) ? slotLabelOverride : slot.ToString().ToUpperInvariant();
        Text slotLbl = UiHelper.CreateText("Slot", row.transform, labelText, 11, AccentGold, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        slotLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 96f;

        bool isOwned = choice != null && choice.IsOwned;
        bool isUsed = isOwned && choice.IsUsed;
        Color badgeBg = isOwned ? (isUsed ? UsedBadgeColor : ActiveBtn) : NewBadgeColor;
        string badgeLabel = isOwned ? (isUsed ? "USED" : "OWNED") : "NEW";
        GameObject badge = UiHelper.CreateUIObject("Badge", row.transform, trackForCleanup: false);
        UiHelper.AddImage(badge, badgeBg);
        LayoutElement badgeLe = badge.AddComponent<LayoutElement>();
        badgeLe.preferredWidth = 48f;
        badgeLe.preferredHeight = 20f;
        Text badgeTxt = UiHelper.CreateText("T", badge.transform, badgeLabel, 10, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold, _font, track: false);
        badgeTxt.rectTransform.anchorMin = Vector2.zero;
        badgeTxt.rectTransform.anchorMax = Vector2.one;
        badgeTxt.rectTransform.offsetMin = Vector2.zero;
        badgeTxt.rectTransform.offsetMax = Vector2.zero;

        string partName = choice?.Part != null
            ? (choice.Quantity > 1 ? $"{choice.Quantity}x {choice.Part.m_uiName}" : choice.Part.m_uiName)
            : "(None)";
        Text nameTxt = UiHelper.CreateText("Name", row.transform, partName, 12, Color.white, TextAnchor.MiddleLeft, FontStyle.Normal, _font, track: false);
        nameTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

        string priceStr = choice?.Part != null
            ? (isOwned ? $"$0 (sell ${choice.SellValue})" : $"${choice.OutOfPocketCost} (sell ${choice.SellValue})")
            : "";
        Text priceTxt = UiHelper.CreateText("Price", row.transform, priceStr, 12, isOwned ? ProfitGreen : MutedText, TextAnchor.MiddleRight, FontStyle.Normal, _font, track: false);
        priceTxt.gameObject.AddComponent<LayoutElement>().preferredWidth = 122f;

        bool isPinned = allowPick && _request.PinnedSlots != null && _request.PinnedSlots.ContainsKey(slot);
        if (isPinned)
        {
            Button unpinBtn = UiHelper.CreateButton("UnpinBtn", row.transform, "PINNED", PinBadgeColor, Color.white, 10, () =>
            {
                _request.PinnedSlots.Remove(slot);
                RunSolve();
            }, _font, track: false);
            LayoutElement uLe = unpinBtn.gameObject.AddComponent<LayoutElement>();
            uLe.preferredWidth = 54f;
            uLe.preferredHeight = 22f;
        }

        if (allowPick)
        {
            Button pickBtn = MakeSmallButton(row.transform, "Pick", 44f, () => OpenPartPicker(slot));
            SetButtonColor(pickBtn, ActiveBtn);
        }
        else
        {
            GameObject pickSpacer = UiHelper.CreateUIObject("PickSpacer", row.transform, trackForCleanup: false);
            pickSpacer.AddComponent<LayoutElement>().preferredWidth = 44f;
        }

        if (choice?.Part != null)
        {
            PartDesc targetPart = choice.Part;
            if (isOwned)
            {
                int targetBuildId = GetTargetBuildId();
                int qty = Math.Max(1, choice.Quantity);
                int requiredUpToRow = samePartOffset + qty;
                bool isTagged = ShoppingListStore.GetReservedOwnedQuantityForPart(targetBuildId, targetPart.m_id) >= requiredUpToRow;
                Button buildBtn = UiHelper.CreateButton(
                    "AddToBuildBtn",
                    row.transform,
                    isTagged ? "In Build ✓" : "Add to Build",
                    isTagged ? UsedBadgeColor : InactiveBtn,
                    Color.white,
                    11,
                    () =>
                    {
                        if (isTagged)
                        {
                            ShoppingListStore.UnreserveOwnedPartForBuild(targetBuildId, targetPart.m_id);
                            if (samePartOffset > 0)
                            {
                                ShoppingListStore.ReserveOwnedPartForBuild(targetBuildId, targetPart.m_id, samePartOffset);
                            }
                            _txtStatus.text = $"Removed {targetPart.m_uiName} from build tags.";
                        }
                        else
                        {
                            ShoppingListStore.ReserveOwnedPartForBuild(targetBuildId, targetPart.m_id, requiredUpToRow);
                            string label = _request.LinkedJobId.HasValue ? $"Job #{_request.LinkedJobId.Value}" : "Rig Build";
                            _txtStatus.text = $"Tagged {requiredUpToRow}x {targetPart.m_uiName} for {label} (floats to top of Inventory).";
                        }
                        RefreshAllUi();
                    },
                    _font,
                    track: false);
                LayoutElement bLe = buildBtn.gameObject.AddComponent<LayoutElement>();
                bLe.preferredWidth = 84f;
                bLe.preferredHeight = 22f;
            }
            else
            {
                int targetBuildId = GetTargetBuildId();
                int inCart = targetBuildId != 0
                    ? ShoppingListStore.GetPlannedNewQuantityForPart(targetBuildId, targetPart.m_id)
                    : ShopAppPatches.GetPartCartQuantity(targetPart);
                int qty = Math.Max(1, choice.Quantity);
                int requiredUpToRow = samePartOffset + qty;
                if (inCart >= requiredUpToRow)
                {
                    Button rmBtn = UiHelper.CreateButton(
                        "RemoveCartBtn",
                        row.transform,
                        qty > 1 ? $"In Cart ({inCart}) ✕" : "In Cart ✕",
                        new Color(0.68f, 0.24f, 0.22f, 1f),
                        Color.white,
                        11,
                        () =>
                        {
                            int removed = ShopAppPatches.RemovePartFromCart(targetPart.m_id, 1);
                            if (removed > 0)
                            {
                                ShoppingListStore.RemoveOneFromCartForJob(targetBuildId, targetPart.m_id);
                                ShopAppPatches.RefreshAllShopBars();
                                EmailAppPatches.RefreshAllOpenEmailUis();
                                _txtStatus.text = $"Removed 1x {targetPart.m_uiName} from Shop cart.";
                            }
                            RefreshAllUi();
                        },
                        _font,
                        track: false);
                    LayoutElement rLe = rmBtn.gameObject.AddComponent<LayoutElement>();
                    rLe.preferredWidth = 84f;
                    rLe.preferredHeight = 22f;
                }
                else
                {
                    int toAdd = samePartOffset > 0 ? Math.Max(1, requiredUpToRow - Math.Max(inCart, samePartOffset)) : Math.Max(1, qty - inCart);
                    Button addBtn = UiHelper.CreateButton(
                        "AddCartSlotBtn",
                        row.transform,
                        inCart > 0 && samePartOffset == 0 ? $"+ Cart ({toAdd})" : "+ Cart",
                        ActionGreen,
                        Color.white,
                        11,
                        () =>
                        {
                            if (targetBuildId > 0)
                            {
                                ShoppingListStore.ActiveTargetJobId = targetBuildId;
                            }
                            if (ShopAppPatches.AddPartToCartForJob(targetBuildId, targetPart, toAdd))
                            {
                                ShopAppPatches.RefreshAllShopBars();
                                EmailAppPatches.RefreshAllOpenEmailUis();
                                _txtStatus.text = $"Added {toAdd}x {targetPart.m_uiName} (${targetPart.m_price * toAdd}) to Shop cart.";
                            }
                            RefreshAllUi();
                        },
                        _font,
                        track: false);
                    LayoutElement aLe = addBtn.gameObject.AddComponent<LayoutElement>();
                    aLe.preferredWidth = 84f;
                    aLe.preferredHeight = 22f;
                }
            }
        }
    }

    private void BuildStuffingHeader()
    {
        GameObject hdr = CreateRow("StuffingHeader", _listContent, 26f, new Color(0.14f, 0.34f, 0.24f, 1f), 6);
        int totalExtra = _result.StuffedParts.Sum(x => x.ExtraProfit);
        Text txt = UiHelper.CreateText("T", hdr.transform,
            $"PCBay Slot-Stuffing Recommendations (Owned Spare Parts → +${totalExtra} extra vs selling loose)",
            12, ProfitGreen, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        txt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
    }

    private void BuildStuffedRow(StuffedPartRecommendation rec, int index)
    {
        Color bg = index % 2 == 0 ? RowEven : RowOdd;
        GameObject row = CreateRow($"Stuff_{index}", _listContent, 28f, bg, 6);
        HorizontalLayoutGroup hlg = row.GetComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;

        Text lbl = UiHelper.CreateText("Slot", row.transform, "STUFF", 10, ProfitGreen, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        lbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 54f;

        Text name = UiHelper.CreateText("Name", row.transform, $"{rec.Quantity}x {rec.Part.m_uiName} ({rec.Part.m_type})", 12, Color.white, TextAnchor.MiddleLeft, FontStyle.Normal, _font, track: false);
        name.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

        Text gain = UiHelper.CreateText("Gain", row.transform, $"Loose ${rec.LooseSaleEstimate} → In-PC ~${rec.InsidePcEstimate} (+${rec.ExtraProfit})", 12, ProfitGreen, TextAnchor.MiddleRight, FontStyle.Bold, _font, track: false);
        gain.gameObject.AddComponent<LayoutElement>().preferredWidth = 240f;
    }

    private void BuildPartPickerOverlay()
    {
        _pickerOverlay = UiHelper.CreateUIObject("PartPickerOverlay", transform, trackForCleanup: false);
        LayoutElement ignoreLe = _pickerOverlay.AddComponent<LayoutElement>();
        ignoreLe.ignoreLayout = true;

        RectTransform ovRt = _pickerOverlay.GetComponent<RectTransform>();
        ovRt.anchorMin = Vector2.zero;
        ovRt.anchorMax = Vector2.one;
        ovRt.offsetMin = Vector2.zero;
        ovRt.offsetMax = Vector2.zero;
        UiHelper.AddImage(_pickerOverlay, new Color(0f, 0f, 0f, 0.72f));

        // Inner modal window
        GameObject modal = UiHelper.CreateUIObject("Modal", _pickerOverlay.transform, trackForCleanup: false);
        RectTransform mRt = modal.GetComponent<RectTransform>();
        mRt.anchorMin = new Vector2(0.03f, 0.04f);
        mRt.anchorMax = new Vector2(0.97f, 0.96f);
        mRt.offsetMin = Vector2.zero;
        mRt.offsetMax = Vector2.zero;
        UiHelper.AddImage(modal, BgDark);

        VerticalLayoutGroup vlg = modal.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(8, 8, 8, 8);
        vlg.spacing = 6f;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        // Modal Header
        GameObject hdr = CreateRow("PickerHeader", modal.transform, 30f, HeaderBlue, 8);
        _pickerTitle = UiHelper.CreateText("Title", hdr.transform, "Select Part", 14, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        _pickerTitle.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

        _pickerUnpinBtn = MakeSmallButton(hdr.transform, "Unpin Slot", 76f, () =>
        {
            _request.PinnedSlots.Remove(_pickerSlot);
            ClosePartPicker();
            RunSolve();
        });
        SetButtonColor(_pickerUnpinBtn, PinBadgeColor);

        Button closeBtn = MakeSmallButton(hdr.transform, "Close", 56f, ClosePartPicker);
        SetButtonColor(closeBtn, new Color(0.62f, 0.20f, 0.20f, 1f));

        // Filter & Search bar
        GameObject fbar = CreateRow("PickerFilterBar", modal.transform, 30f, PanelBg, 6);
        _pickerFilterAll = MakeSmallButton(fbar.transform, "All", 46f, () => { _pickerSource = PickerSourceFilter.All; RebuildPickerList(); });
        _pickerFilterOwned = MakeSmallButton(fbar.transform, "Owned", 60f, () => { _pickerSource = PickerSourceFilter.Owned; RebuildPickerList(); });
        _pickerFilterShop = MakeSmallButton(fbar.transform, "Shop", 54f, () => { _pickerSource = PickerSourceFilter.Shop; RebuildPickerList(); });

        _pickerCompatBtn = MakeSmallButton(fbar.transform, "Compat: ON", 88f, () =>
        {
            _pickerCompatOnly = !_pickerCompatOnly;
            ReloadPickerCandidates();
        });

        Text searchLbl = UiHelper.CreateText("SearchLbl", fbar.transform, "Search:", 12, MutedText, TextAnchor.MiddleRight, FontStyle.Bold, _font, track: false);
        searchLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 54f;

        GameObject searchGo = UiHelper.CreateUIObject("PickerSearch", fbar.transform, trackForCleanup: false);
        Image searchBg = UiHelper.AddImage(searchGo, new Color(0.08f, 0.10f, 0.14f, 1f));
        LayoutElement sLe = searchGo.AddComponent<LayoutElement>();
        sLe.flexibleWidth = 1f;
        sLe.preferredHeight = 24f;

        Text ph = UiHelper.CreateText("Placeholder", searchGo.transform, "Type part name or brand...", 12, new Color(0.50f, 0.56f, 0.65f, 1f), TextAnchor.MiddleLeft, FontStyle.Italic, _font, track: false);
        ph.rectTransform.anchorMin = Vector2.zero;
        ph.rectTransform.anchorMax = Vector2.one;
        ph.rectTransform.offsetMin = new Vector2(8f, 2f);
        ph.rectTransform.offsetMax = new Vector2(-8f, -2f);

        Text st = UiHelper.CreateText("Text", searchGo.transform, "", 12, Color.white, TextAnchor.MiddleLeft, FontStyle.Normal, _font, track: false);
        st.supportRichText = false;
        st.rectTransform.anchorMin = Vector2.zero;
        st.rectTransform.anchorMax = Vector2.one;
        st.rectTransform.offsetMin = new Vector2(8f, 2f);
        st.rectTransform.offsetMax = new Vector2(-8f, -2f);

        _pickerSearchInput = searchGo.AddComponent<InputField>();
        _pickerSearchInput.targetGraphic = searchBg;
        _pickerSearchInput.textComponent = st;
        _pickerSearchInput.placeholder = ph;
        _pickerSearchInput.caretColor = Color.white;
        _pickerSearchInput.selectionColor = new Color(0.20f, 0.50f, 0.85f, 0.45f);
        _pickerSearchInput.onValueChanged.AddListener(val =>
        {
            _pickerSearch = val ?? "";
            RebuildPickerList();
        });

        // Brand filter bar (horizontally scrollable pills)
        GameObject brandBar = CreateRow("PickerBrandBar", modal.transform, 28f, PanelBg, 6);
        Text brandLbl = UiHelper.CreateText("BrandLbl", brandBar.transform, "Brand:", 11, MutedText, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        brandLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 44f;

        GameObject brandScrollGo = UiHelper.CreateUIObject("BrandScroll", brandBar.transform, trackForCleanup: false);
        LayoutElement bsLe = brandScrollGo.AddComponent<LayoutElement>();
        bsLe.flexibleWidth = 1f;
        bsLe.preferredHeight = 24f;

        ScrollRect brandScroll = brandScrollGo.AddComponent<ScrollRect>();
        brandScroll.horizontal = true;
        brandScroll.vertical = false;
        brandScroll.movementType = ScrollRect.MovementType.Clamped;
        brandScroll.scrollSensitivity = 24f;

        GameObject bVp = UiHelper.CreateUIObject("Viewport", brandScrollGo.transform, trackForCleanup: false);
        RectTransform bVpRt = bVp.GetComponent<RectTransform>();
        bVpRt.anchorMin = Vector2.zero;
        bVpRt.anchorMax = Vector2.one;
        bVpRt.offsetMin = Vector2.zero;
        bVpRt.offsetMax = Vector2.zero;
        bVp.AddComponent<RectMask2D>();
        UiHelper.AddImage(bVp, new Color(0f, 0f, 0f, 0.01f));

        GameObject bContent = UiHelper.CreateUIObject("Content", bVp.transform, trackForCleanup: false);
        RectTransform bContentRt = bContent.GetComponent<RectTransform>();
        bContentRt.anchorMin = new Vector2(0f, 0f);
        bContentRt.anchorMax = new Vector2(0f, 1f);
        bContentRt.pivot = new Vector2(0f, 0.5f);
        bContentRt.offsetMin = Vector2.zero;
        bContentRt.offsetMax = Vector2.zero;

        HorizontalLayoutGroup bHlg = bContent.AddComponent<HorizontalLayoutGroup>();
        bHlg.spacing = 4f;
        bHlg.childAlignment = TextAnchor.MiddleLeft;
        bHlg.childControlWidth = true;
        bHlg.childControlHeight = true;
        bHlg.childForceExpandWidth = false;
        bHlg.childForceExpandHeight = false;

        ContentSizeFitter bCsf = bContent.AddComponent<ContentSizeFitter>();
        bCsf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;

        brandScroll.viewport = bVpRt;
        brandScroll.content = bContentRt;
        _pickerBrandContent = bContent.transform;

        // Slot-specific spec filters bar (horizontally scrollable facet pills)
        _pickerSpecBar = CreateRow("PickerSpecBar", modal.transform, 28f, PanelBg, 6);
        Text specLbl = UiHelper.CreateText("SpecLbl", _pickerSpecBar.transform, "Specs:", 11, MutedText, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
        specLbl.gameObject.AddComponent<LayoutElement>().preferredWidth = 44f;

        GameObject specScrollGo = UiHelper.CreateUIObject("SpecScroll", _pickerSpecBar.transform, trackForCleanup: false);
        LayoutElement ssLe = specScrollGo.AddComponent<LayoutElement>();
        ssLe.flexibleWidth = 1f;
        ssLe.preferredHeight = 24f;

        ScrollRect specScroll = specScrollGo.AddComponent<ScrollRect>();
        specScroll.horizontal = true;
        specScroll.vertical = false;
        specScroll.movementType = ScrollRect.MovementType.Clamped;
        specScroll.scrollSensitivity = 24f;

        GameObject sVp = UiHelper.CreateUIObject("Viewport", specScrollGo.transform, trackForCleanup: false);
        RectTransform sVpRt = sVp.GetComponent<RectTransform>();
        sVpRt.anchorMin = Vector2.zero;
        sVpRt.anchorMax = Vector2.one;
        sVpRt.offsetMin = Vector2.zero;
        sVpRt.offsetMax = Vector2.zero;
        sVp.AddComponent<RectMask2D>();
        UiHelper.AddImage(sVp, new Color(0f, 0f, 0f, 0.01f));

        GameObject sContent = UiHelper.CreateUIObject("Content", sVp.transform, trackForCleanup: false);
        RectTransform sContentRt = sContent.GetComponent<RectTransform>();
        sContentRt.anchorMin = new Vector2(0f, 0f);
        sContentRt.anchorMax = new Vector2(0f, 1f);
        sContentRt.pivot = new Vector2(0f, 0.5f);
        sContentRt.offsetMin = Vector2.zero;
        sContentRt.offsetMax = Vector2.zero;

        HorizontalLayoutGroup sHlg = sContent.AddComponent<HorizontalLayoutGroup>();
        sHlg.spacing = 4f;
        sHlg.childAlignment = TextAnchor.MiddleLeft;
        sHlg.childControlWidth = true;
        sHlg.childControlHeight = true;
        sHlg.childForceExpandWidth = false;
        sHlg.childForceExpandHeight = false;

        ContentSizeFitter sCsf = sContent.AddComponent<ContentSizeFitter>();
        sCsf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;

        specScroll.viewport = sVpRt;
        specScroll.content = sContentRt;
        _pickerSpecContent = sContent.transform;

        _pickerClearFiltersBtn = MakeSmallButton(_pickerSpecBar.transform, "Reset", 48f, () =>
        {
            _pickerBrand = "";
            _pickerSelectedFacets.Clear();
            _pickerSearch = "";
            if (_pickerSearchInput != null) _pickerSearchInput.text = "";
            RebuildPickerBrandBar();
            RebuildPickerSpecBar();
            RebuildPickerList();
        });
        SetButtonColor(_pickerClearFiltersBtn, PinBadgeColor);
        _pickerClearFiltersBtn.gameObject.SetActive(false);

        // Scrollable list
        GameObject scrollGo = UiHelper.CreateUIObject("PickerScrollView", modal.transform, trackForCleanup: false);
        UiHelper.AddImage(scrollGo, new Color(0.09f, 0.12f, 0.16f, 1f));
        LayoutElement scrollLe = scrollGo.AddComponent<LayoutElement>();
        scrollLe.flexibleHeight = 1f;
        scrollLe.minHeight = 160f;

        ScrollRect scroll = scrollGo.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 32f;

        GameObject viewport = UiHelper.CreateUIObject("Viewport", scrollGo.transform, trackForCleanup: false);
        RectTransform vpRt = viewport.GetComponent<RectTransform>();
        vpRt.anchorMin = Vector2.zero;
        vpRt.anchorMax = Vector2.one;
        vpRt.offsetMin = Vector2.zero;
        vpRt.offsetMax = Vector2.zero;
        viewport.AddComponent<RectMask2D>();
        UiHelper.AddImage(viewport, new Color(0f, 0f, 0f, 0.01f));

        GameObject content = UiHelper.CreateUIObject("Content", viewport.transform, trackForCleanup: false);
        RectTransform contentRt = content.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0f, 1f);
        contentRt.anchorMax = new Vector2(1f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.offsetMin = Vector2.zero;
        contentRt.offsetMax = Vector2.zero;

        VerticalLayoutGroup cVlg = content.AddComponent<VerticalLayoutGroup>();
        cVlg.padding = new RectOffset(4, 4, 4, 4);
        cVlg.spacing = 2f;
        cVlg.childControlWidth = true;
        cVlg.childControlHeight = true;
        cVlg.childForceExpandWidth = true;
        cVlg.childForceExpandHeight = false;

        ContentSizeFitter csf = content.AddComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        scroll.viewport = vpRt;
        scroll.content = contentRt;
        _pickerListContent = content.transform;

        // Footer count text
        GameObject foot = CreateRow("PickerFooter", modal.transform, 22f, PanelBg, 8);
        _pickerCountText = UiHelper.CreateText("Count", foot.transform, "", 11, MutedText, TextAnchor.MiddleLeft, FontStyle.Italic, _font, track: false);
        _pickerCountText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

        _pickerOverlay.SetActive(false);
    }

    private void OpenPartPicker(RigSlotKind slot)
    {
        if (_pickerOverlay == null) return;
        _pickerSelectingPreferredCase = false;
        _pickerSlot = slot;
        _pickerSource = PickerSourceFilter.All;
        _pickerCompatOnly = slot != RigSlotKind.Cpu && slot != RigSlotKind.Motherboard;
        _pickerBrand = "";
        _pickerSelectedFacets.Clear();
        _pickerSearch = "";
        if (_pickerSearchInput != null) _pickerSearchInput.text = "";

        _pickerTitle.text = $"Select {slot.ToString().ToUpperInvariant()} (Manually Pick & Pin)";
        _pickerUnpinBtn.gameObject.SetActive(_request.PinnedSlots != null && _request.PinnedSlots.ContainsKey(slot));
        if (_pickerCompatBtn != null) _pickerCompatBtn.gameObject.SetActive(true);
        _pickerOverlay.SetActive(true);
        _pickerOverlay.transform.SetAsLastSibling();

        ReloadPickerCandidates();
    }

    private void OpenPreferredCasePicker()
    {
        if (_pickerOverlay == null) return;
        _pickerSelectingPreferredCase = true;
        _pickerSlot = RigSlotKind.Case;
        _pickerSource = PickerSourceFilter.All;
        _pickerCompatOnly = false;
        _pickerBrand = "";
        _pickerSelectedFacets.Clear();
        _pickerSearch = "";
        if (_pickerSearchInput != null) _pickerSearchInput.text = "";

        _pickerTitle.text = "Select Preferred Case (Configuration)";
        _pickerUnpinBtn.gameObject.SetActive(false);
        if (_pickerCompatBtn != null) _pickerCompatBtn.gameObject.SetActive(false);
        _pickerOverlay.SetActive(true);
        _pickerOverlay.transform.SetAsLastSibling();

        ReloadPickerCandidates();
    }

    private void ClosePartPicker()
    {
        if (_pickerOverlay != null)
        {
            _pickerOverlay.SetActive(false);
        }
    }

    private void ReloadPickerCandidates()
    {
        _pickerCandidates = _pickerSelectingPreferredCase
            ? RigDesignerSolver.GetAllCaseCandidatesForConfig()
            : RigDesignerSolver.GetPickerCandidates(
                _result,
                _pickerSlot,
                _pickerCompatOnly,
                ownedFilter: _request.OwnedFilter,
                forJobId: _request.LinkedJobId ?? _activeSessionId,
                softReserved: BuildSoftReservedOwnedParts(_activeSessionId));
        _pickerFacets = RigDesignerSolver.GetSlotFilterFacets(_pickerSlot, _pickerCandidates);
        RebuildPickerBrandBar();
        RebuildPickerSpecBar();
        RebuildPickerList();
    }

    private void RebuildPickerSpecBar()
    {
        if (_pickerSpecContent == null || _pickerSpecBar == null) return;
        for (int i = _pickerSpecContent.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(_pickerSpecContent.GetChild(i).gameObject);
        }

        if (_pickerFacets == null || _pickerFacets.Count == 0)
        {
            _pickerSpecBar.SetActive(false);
            return;
        }

        _pickerSpecBar.SetActive(true);

        for (int f = 0; f < _pickerFacets.Count; f++)
        {
            PickerFacet facet = _pickerFacets[f];
            if (f > 0)
            {
                GameObject sep = UiHelper.CreateUIObject("Sep", _pickerSpecContent, trackForCleanup: false);
                sep.AddComponent<LayoutElement>().preferredWidth = 8f;
            }

            string lblText = facet.Label + ":";
            Text flbl = UiHelper.CreateText("FLbl_" + facet.Key, _pickerSpecContent, lblText, 11, AccentGold, TextAnchor.MiddleLeft, FontStyle.Bold, _font, track: false);
            flbl.gameObject.AddComponent<LayoutElement>().preferredWidth = Mathf.Clamp(lblText.Length * 6.8f + 4f, 30f, 76f);

            _pickerSelectedFacets.TryGetValue(facet.Key, out string activeVal);

            foreach (string val in facet.Values)
            {
                string capturedKey = facet.Key;
                string capturedVal = val;
                bool isActive = string.Equals(activeVal, val, StringComparison.OrdinalIgnoreCase);
                float pillW = Mathf.Clamp(val.Length * 7.0f + 14f, 36f, 110f);

                Button btn = MakeSmallButton(_pickerSpecContent, val, pillW, () =>
                {
                    if (_pickerSelectedFacets.TryGetValue(capturedKey, out string cur) &&
                        string.Equals(cur, capturedVal, StringComparison.OrdinalIgnoreCase))
                    {
                        _pickerSelectedFacets.Remove(capturedKey);
                    }
                    else
                    {
                        _pickerSelectedFacets[capturedKey] = capturedVal;
                    }
                    RebuildPickerSpecBar();
                    RebuildPickerList();
                });
                SetButtonColor(btn, isActive ? ActiveBtn : InactiveBtn);
            }
        }
    }

    private void RebuildPickerBrandBar()
    {
        if (_pickerBrandContent == null) return;
        for (int i = _pickerBrandContent.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(_pickerBrandContent.GetChild(i).gameObject);
        }

        List<string> brands = _pickerCandidates
            .Where(c => c?.Choice?.Part != null && !string.IsNullOrEmpty(c.Choice.Part.m_manufacturer))
            .Select(c => c.Choice.Part.m_manufacturer)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(b => b, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrEmpty(_pickerBrand) && !brands.Any(b => string.Equals(b, _pickerBrand, StringComparison.OrdinalIgnoreCase)))
        {
            _pickerBrand = "";
        }

        AddBrandPill("All", "");
        foreach (string brand in brands)
        {
            AddBrandPill(brand, brand);
        }
    }

    private void AddBrandPill(string label, string brandValue)
    {
        bool active = string.Equals(_pickerBrand ?? "", brandValue ?? "", StringComparison.OrdinalIgnoreCase);
        float width = Mathf.Clamp(label.Length * 7.2f + 16f, 38f, 120f);
        Button btn = MakeSmallButton(_pickerBrandContent, label, width, () =>
        {
            _pickerBrand = brandValue;
            RebuildPickerBrandBar();
            RebuildPickerList();
        });
        SetButtonColor(btn, active ? ActiveBtn : InactiveBtn);
    }

    private void RebuildPickerList()
    {
        SetButtonColor(_pickerFilterAll, _pickerSource == PickerSourceFilter.All ? ActiveBtn : InactiveBtn);
        SetButtonColor(_pickerFilterOwned, _pickerSource == PickerSourceFilter.Owned ? UsedBadgeColor : InactiveBtn);
        SetButtonColor(_pickerFilterShop, _pickerSource == PickerSourceFilter.Shop ? NewBadgeColor : InactiveBtn);

        SetButtonColor(_pickerCompatBtn, _pickerCompatOnly ? UsedBadgeColor : PinBadgeColor);
        Text ct = _pickerCompatBtn.GetComponentInChildren<Text>();
        if (ct != null) ct.text = _pickerCompatOnly ? "Compat: ON" : "Compat: ALL";

        for (int i = _pickerListContent.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(_pickerListContent.GetChild(i).gameObject);
        }

        if (_pickerClearFiltersBtn != null)
        {
            bool anyFilter = !string.IsNullOrEmpty(_pickerBrand) || _pickerSelectedFacets.Count > 0 || !string.IsNullOrEmpty(_pickerSearch);
            _pickerClearFiltersBtn.gameObject.SetActive(anyFilter);
        }

        string q = (_pickerSearch ?? "").Trim();
        List<PickerCandidate> filtered = new();
        foreach (PickerCandidate pc in _pickerCandidates)
        {
            if (_pickerSource == PickerSourceFilter.Owned && !pc.Choice.IsOwned) continue;
            if (_pickerSource == PickerSourceFilter.Shop && pc.Choice.IsOwned) continue;
            if (!string.IsNullOrEmpty(_pickerBrand) &&
                !string.Equals(pc.Choice.Part?.m_manufacturer ?? "", _pickerBrand, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (_pickerSelectedFacets.Count > 0 && _pickerFacets != null)
            {
                bool matchesAll = true;
                foreach (PickerFacet facet in _pickerFacets)
                {
                    if (_pickerSelectedFacets.TryGetValue(facet.Key, out string selectedVal) &&
                        !string.IsNullOrEmpty(selectedVal) &&
                        facet.Matcher != null &&
                        !facet.Matcher(pc.Choice.Part, selectedVal))
                    {
                        matchesAll = false;
                        break;
                    }
                }
                if (!matchesAll) continue;
            }
            if (!string.IsNullOrEmpty(q))
            {
                string name = pc.Choice.Part?.m_uiName ?? "";
                string mfr = pc.Choice.Part?.m_manufacturer ?? "";
                if (name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    mfr.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 &&
                    (pc.StatSummary ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
            }
            filtered.Add(pc);
        }

        const int maxShown = 80;
        int shown = Math.Min(filtered.Count, maxShown);

        RigPartChoice currentChoice = _result?.GetSlot(_pickerSlot);
        string currentPrefId = _pickerSelectingPreferredCase ? Plugin.PreferredCaseId : null;

        for (int i = 0; i < shown; i++)
        {
            PickerCandidate pc = filtered[i];
            RigPartChoice choice = pc.Choice;
            bool isSelected = _pickerSelectingPreferredCase
                ? (!string.IsNullOrEmpty(currentPrefId) && string.Equals(choice.Part.m_id, currentPrefId, StringComparison.OrdinalIgnoreCase))
                : (currentChoice?.Part != null &&
                   currentChoice.Part.m_id == choice.Part.m_id &&
                   currentChoice.IsOwned == choice.IsOwned);

            Color bg = isSelected
                ? new Color(0.16f, 0.34f, 0.52f, 1f)
                : (i % 2 == 0 ? RowEven : RowOdd);
            GameObject row = CreateRow($"Pick_{i}", _pickerListContent, 26f, bg, 6);

            GameObject badge = UiHelper.CreateUIObject("Badge", row.transform, trackForCleanup: false);
            bool isLockedInConfig = _pickerSelectingPreferredCase && !pc.IsCompatible;
            Color badgeColor = choice.IsOwned ? UsedBadgeColor : (isLockedInConfig ? InactiveBtn : NewBadgeColor);
            string badgeLabel = choice.IsOwned ? "USED" : (isLockedInConfig ? "LOCK" : "NEW");
            UiHelper.AddImage(badge, badgeColor);
            LayoutElement bLe = badge.AddComponent<LayoutElement>();
            bLe.preferredWidth = 42f;
            bLe.preferredHeight = 18f;
            Text bt = UiHelper.CreateText("T", badge.transform, badgeLabel, 10, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold, _font, track: false);
            bt.rectTransform.anchorMin = Vector2.zero;
            bt.rectTransform.anchorMax = Vector2.one;
            bt.rectTransform.offsetMin = Vector2.zero;
            bt.rectTransform.offsetMax = Vector2.zero;

            Text nameTxt = UiHelper.CreateText("Name", row.transform, choice.Part.m_uiName, 12, Color.white, TextAnchor.MiddleLeft, isSelected ? FontStyle.Bold : FontStyle.Normal, _font, track: false);
            nameTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            Text statTxt = UiHelper.CreateText("Stat", row.transform, pc.StatSummary ?? "", 11, MutedText, TextAnchor.MiddleRight, FontStyle.Normal, _font, track: false);
            statTxt.gameObject.AddComponent<LayoutElement>().preferredWidth = 175f;

            string priceStr = choice.IsOwned ? $"$0 (sell ${choice.SellValue})" : $"${choice.OutOfPocketCost} (sell ${choice.SellValue})";
            Text priceTxt = UiHelper.CreateText("Price", row.transform, priceStr, 11, choice.IsOwned ? ProfitGreen : AccentGold, TextAnchor.MiddleRight, FontStyle.Normal, _font, track: false);
            priceTxt.gameObject.AddComponent<LayoutElement>().preferredWidth = 112f;

            PickerCandidate captured = pc;
            string btnText = _pickerSelectingPreferredCase ? "Set" : (pc.IsCompatible ? "Select" : "Switch");
            Button selBtn = MakeSmallButton(row.transform, btnText, 58f, () => OnPickPart(captured));
            SetButtonColor(selBtn, pc.IsCompatible ? ActionGreen : PinBadgeColor);
        }

        if (_pickerSelectingPreferredCase)
        {
            _pickerCountText.text = filtered.Count > maxShown
                ? $"Showing {shown} of {filtered.Count} matching cases — type in Search or filter by Brand/Fits to narrow down."
                : $"Showing {filtered.Count} case(s). The preferred case will be used for all builds unless incompatible or locked.";
        }
        else
        {
            _pickerCountText.text = filtered.Count > maxShown
                ? $"Showing {shown} of {filtered.Count} matching parts — type in Search to narrow down. (Tip: 'Switch' auto-adapts other unpinned slots.)"
                : $"Showing {filtered.Count} matching part(s). Picked parts are pinned; click PIN or Unpin to let the solver choose freely again.";
        }
    }

    private void OnPickPart(PickerCandidate pc)
    {
        if (pc?.Choice?.Part == null) return;

        if (_pickerSelectingPreferredCase)
        {
            Plugin.PreferredCaseId = pc.Choice.Part.m_id;
            ClosePartPicker();
            RefreshConfigTabUi();
            RunSolve();
            return;
        }

        RigPartChoice chosen = pc.Choice;
        _request.PinnedSlots[_pickerSlot] = chosen;
        ClosePartPicker();

        bool forceResolveForGpu = _pickerSlot == RigSlotKind.Gpu && (_request.AllowDualGpu || (_result != null && _result.Gpu2 != null));
        bool compatNow = !forceResolveForGpu && _result != null && _result.Success && RigDesignerSolver.IsChoiceCompatibleWithRig(_result, _pickerSlot, chosen);
        if (compatNow)
        {
            _result.SetSlot(_pickerSlot, chosen);
            RigDesignerSolver.RecalculateMetrics(_result, includeStuffing: _request.Mode == RigSolverMode.MaxPCBayProfit);
            _result.StatusMessage = $"Pinned {_pickerSlot}: {chosen.Part.m_uiName} ({(chosen.IsOwned ? "USED" : "NEW")}).";
            RefreshAllUi();
        }
        else
        {
            // Platform/compatibility change: clear conflicting pins if needed and re-solve around the newly pinned part
            _request.SessionId = _activeSessionId;
            _request.SoftReservedOwnedParts = BuildSoftReservedOwnedParts(_activeSessionId);
            RigDesignResult solved = RigDesignerSolver.Solve(_request);
            if (!solved.Success && _request.PinnedSlots.Count > 1)
            {
                // Keep only this newly pinned slot if another old pin conflicted with it
                _request.PinnedSlots.Clear();
                _request.PinnedSlots[_pickerSlot] = chosen;
                solved = RigDesignerSolver.Solve(_request);
            }
            _result = solved;
            if (Sessions.TryGetValue(_activeSessionId, out RigBuildSession active))
            {
                active.Result = _result;
            }
            RefreshAllUi();
        }
    }

    private int GetTargetBuildId()
    {
        return _request.LinkedJobId ?? _activeSessionId;
    }

    private void OnTagAllUsed()
    {
        if (_result == null || !_result.Success) return;
        int targetId = GetTargetBuildId();
        int count = 0;

        Dictionary<string, int> ownedToTag = new(StringComparer.OrdinalIgnoreCase);

        foreach (RigPartChoice choice in _result.AllCoreChoices())
        {
            if (choice?.Part != null && choice.IsOwned)
            {
                int q = Math.Max(1, choice.Quantity);
                ownedToTag.TryGetValue(choice.Part.m_id, out int cur);
                ownedToTag[choice.Part.m_id] = cur + q;
            }
        }

        if (_result.StuffedParts != null)
        {
            foreach (StuffedPartRecommendation rec in _result.StuffedParts)
            {
                if (rec?.Part != null && rec.Quantity > 0)
                {
                    ownedToTag.TryGetValue(rec.Part.m_id, out int cur);
                    ownedToTag[rec.Part.m_id] = cur + rec.Quantity;
                }
            }
        }

        foreach (KeyValuePair<string, int> kv in ownedToTag)
        {
            ShoppingListStore.ReserveOwnedPartForBuild(targetId, kv.Key, kv.Value);
            count += kv.Value;
        }

        string label = _request.LinkedJobId.HasValue ? $"Job #{_request.LinkedJobId.Value}" : "Rig Build";
        _txtStatus.text = count > 0
            ? $"Tagged {count} owned part(s) for {label} (floats to top of Inventory)."
            : "No owned parts in this rig to tag.";
        RefreshAllUi();
    }

    private void OnAddMissingToCart()
    {
        if (_result == null || !_result.Success) return;
        int added = RigDesignerSolver.AddMissingNewPartsToCart(_result, GetTargetBuildId());
        _txtStatus.text = added > 0
            ? $"Added {added} missing new part(s) to Shop cart!"
            : "All required new parts are already in your Shop cart (or owned).";
        RefreshAllUi();
    }

    private void OnOpenShop()
    {
        OS os = GetComponentInParent<OS>();
        if (os == null) return;
        if (_request.LinkedJobId.HasValue)
        {
            Job job = ShoppingListStore.FindJobById(_request.LinkedJobId.Value);
            if (job != null)
            {
                OsNavigation.OpenShopForJob(os, job);
                return;
            }
        }

        OSProgramDesc shop = OsNavigation.FindShopProgram(PartDesc.ShopID.PartsShop);
        if (shop != null)
        {
            os.Launch(shop);
        }
    }

    private GameObject CreateRow(string name, Transform parent, float height, Color bg, int padX)
    {
        GameObject row = UiHelper.CreateUIObject(name, parent, trackForCleanup: false);
        UiHelper.AddImage(row, bg);
        LayoutElement le = row.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        le.flexibleHeight = 0f;

        HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(padX, padX, 2, 2);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = false;
        return row;
    }

    private Button MakeBarButton(Transform parent, string label, float width, UnityEngine.Events.UnityAction onClick)
    {
        Button btn = UiHelper.CreateButton("Btn_" + label, parent, label, InactiveBtn, Color.white, 12, onClick, _font, track: false);
        LayoutElement le = btn.gameObject.AddComponent<LayoutElement>();
        le.preferredWidth = width;
        le.preferredHeight = 26f;
        return btn;
    }

    private Button MakeSmallButton(Transform parent, string label, float width, UnityEngine.Events.UnityAction onClick)
    {
        Button btn = UiHelper.CreateButton("Sm_" + label, parent, label, InactiveBtn, Color.white, 11, onClick, _font, track: false);
        LayoutElement le = btn.gameObject.AddComponent<LayoutElement>();
        le.preferredWidth = width;
        le.preferredHeight = 22f;
        return btn;
    }

    private static void SetButtonColor(Button btn, Color c)
    {
        if (btn == null) return;
        Image img = btn.GetComponent<Image>();
        if (img != null) img.color = c;
    }
}

public static class RigDesignerOsPatches
{
    public const string ProgramId = "PCBSJS_RIG_DESIGNER";
    public const string ProgramTitle = "Rig Designer";

    private static readonly MethodInfo AddProgramIconMethod =
        typeof(OS).GetMethod("AddProgramIcon", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo ProgramsInstalledField =
        typeof(OS).GetField("m_programsInstalled", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo IconsField =
        typeof(OS).GetField("m_icons", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo NextIconXField =
        typeof(OS).GetField("m_nextIconX", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo NextIconYField =
        typeof(OS).GetField("m_nextIconY", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo DesktopRectField =
        typeof(OS).GetField("m_desktopRect", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly FieldInfo StartMenuField =
        typeof(OS).GetField("m_startMenu", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly MethodInfo CloseStartMenuMethod =
        typeof(OS).GetMethod("CloseStartMenu", BindingFlags.NonPublic | BindingFlags.Instance);

    private static GameObject _templateRoot;
    private static OSProgramDesc _programDesc;
    private static Sprite _iconSprite;

    public static OSProgramDesc GetOrCreateProgramDesc()
    {
        if (_programDesc != null && _programDesc.m_panel != null)
        {
            return _programDesc;
        }

        if (_templateRoot != null)
        {
            UnityEngine.Object.Destroy(_templateRoot);
        }

        _templateRoot = new GameObject("PCBSJS_RigDesigner_TemplateRoot");
        _templateRoot.SetActive(false);
        UnityEngine.Object.DontDestroyOnLoad(_templateRoot);

        GameObject panelPrefab = new GameObject("PCBSJS_RigDesigner_Panel", typeof(RectTransform));
        panelPrefab.transform.SetParent(_templateRoot.transform, false);
        panelPrefab.AddComponent<RigDesignerApp>();

        OSProgramDesc emailDesc = OsNavigation.FindEmailProgram();
        float targetHeight = emailDesc != null && emailDesc.m_initHeight > 200f ? emailDesc.m_initHeight : 520f;
        float minHeight = emailDesc != null && emailDesc.m_minHeight > 200f ? Mathf.Min(emailDesc.m_minHeight, targetHeight) : 440f;

        _programDesc = _templateRoot.AddComponent<OSProgramDesc>();
        _programDesc.m_id = ProgramId;
        _programDesc.m_icon = GetOrCreateIconSprite();
        _programDesc.m_panel = panelPrefab;
        _programDesc.m_initWidth = 860f;
        _programDesc.m_initHeight = targetHeight;
        _programDesc.m_minWidth = 720f;
        _programDesc.m_minHeight = minHeight;
        _programDesc.m_gbMem = 0.05f;
        _programDesc.m_resizable = true;
        _programDesc.m_canBeInstalled = false;
        _programDesc.m_canBeUninstalled = false;
        _programDesc.m_autoCloseTime = -1f;

        return _programDesc;
    }

    public static void InitializeExisting()
    {
        foreach (OS os in UnityEngine.Object.FindObjectsOfType<OS>())
        {
            if (os != null && os.gameObject.activeInHierarchy)
            {
                TryAttachDesktopIcon(os);
            }
        }
    }

    public static void Cleanup()
    {
        RigDesignerApp.ClearSessions();

        // Close any open Rig Designer windows and remove injected icons cleanly on hot-reload
        foreach (RigDesignerApp app in UnityEngine.Object.FindObjectsOfType<RigDesignerApp>())
        {
            if (app == null) continue;
            WindowFrame wf = app.GetComponentInParent<WindowFrame>();
            OS os = app.GetComponentInParent<OS>();
            if (wf != null && os != null)
            {
                os.CloseWindow(wf);
            }
            else
            {
                UnityEngine.Object.Destroy(app.gameObject);
            }
        }

        foreach (OS os in UnityEngine.Object.FindObjectsOfType<OS>())
        {
            if (os == null) continue;
            CloseStartMenuMethod?.Invoke(os, null);
            if (IconsField?.GetValue(os) is List<ProgramIcon> icons)
            {
                for (int i = icons.Count - 1; i >= 0; i--)
                {
                    ProgramIcon icon = icons[i];
                    if (icon != null && icon.m_text != null && icon.m_text.text == ProgramTitle)
                    {
                        icons.RemoveAt(i);
                        UnityEngine.Object.Destroy(icon.gameObject);
                    }
                }
            }
        }

        if (_templateRoot != null)
        {
            UnityEngine.Object.Destroy(_templateRoot);
            _templateRoot = null;
            _programDesc = null;
        }
    }

    private static bool IsOfficeShopComputer(OS os)
    {
        if (os == null) return false;

        BenchSlot slot = os.GetComponentInParent<BenchSlot>();
        if (slot != null)
        {
            return slot.m_type == BenchSlot.Type.SHOP_COMPUTER;
        }

        if (ProgramsInstalledField?.GetValue(os) is string[] progs)
        {
            OSProgramDesc emailDesc = OsNavigation.FindEmailProgram();
            OSProgramDesc shopDesc = OsNavigation.FindShopProgram(PartDesc.ShopID.PartsShop);
            return progs.Any(p =>
                (emailDesc != null && string.Equals(p, emailDesc.m_id, StringComparison.OrdinalIgnoreCase)) ||
                (shopDesc != null && string.Equals(p, shopDesc.m_id, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(p, "EMAIL", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p, "SHOP", StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    public static void TryAttachDesktopIcon(OS os)
    {
        if (!IsOfficeShopComputer(os) || AddProgramIconMethod == null)
        {
            return;
        }

        List<ProgramIcon> icons = IconsField?.GetValue(os) as List<ProgramIcon>;
        if (icons != null && icons.Any(ic => ic != null && ic.m_text != null && ic.m_text.text == ProgramTitle))
        {
            return;
        }

        int insertSiblingIdx = -1;
        if (icons != null && icons.Count > 0)
        {
            ProgramIcon lastIcon = icons.LastOrDefault(ic => ic != null);
            if (lastIcon != null)
            {
                insertSiblingIdx = lastIcon.transform.GetSiblingIndex() + 1;
            }
        }

        // Recompute the exact next desktop grid slot from existing icons so F6 hot-reloads never drift
        if (icons != null && NextIconXField != null && NextIconYField != null && DesktopRectField != null)
        {
            Rect desktopRect = (Rect)DesktopRectField.GetValue(os);
            if (desktopRect.height > 100f)
            {
                float x = 100f;
                float y = desktopRect.height - 100f;
                int existingCount = icons.Count(ic => ic != null);
                for (int i = 0; i < existingCount; i++)
                {
                    y -= 100f;
                    if (y - 100f < 0f)
                    {
                        x += 120f;
                        y = desktopRect.height - 100f;
                    }
                }
                NextIconXField.SetValue(os, x);
                NextIconYField.SetValue(os, y);
            }
        }

        OSProgramDesc desc = GetOrCreateProgramDesc();
        AddProgramIconMethod.Invoke(os, new object[] { desc });

        // Keep desktop icon behind open windows (important during F6 hot-reload)
        if (insertSiblingIdx >= 0 && icons != null && icons.Count > 0)
        {
            ProgramIcon added = icons[icons.Count - 1];
            if (added != null)
            {
                added.transform.SetSiblingIndex(insertSiblingIdx);
            }
        }
    }

    public static void TryAttachStartMenuItem(OS os)
    {
        if (!IsOfficeShopComputer(os))
        {
            return;
        }

        StartMenu startMenu = StartMenuField?.GetValue(os) as StartMenu;
        if (startMenu == null)
        {
            return;
        }

        foreach (StartMenuItem item in startMenu.GetComponentsInChildren<StartMenuItem>(true))
        {
            if (item != null && item.m_name != null && item.m_name.text == ProgramTitle)
            {
                return;
            }
        }

        startMenu.AddItem(GetOrCreateProgramDesc());
    }

    private static Sprite GetOrCreateIconSprite()
    {
        if (_iconSprite != null) return _iconSprite;

        const int size = 64;
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        Color bg = new(0.11f, 0.34f, 0.62f, 1f);
        Color border = new(0.32f, 0.72f, 1f, 1f);
        Color chip = new(0.95f, 0.82f, 0.30f, 1f);
        Color clear = new(0f, 0f, 0f, 0f);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                bool inRounded = x >= 4 && x < size - 4 && y >= 4 && y < size - 4;
                if (!inRounded)
                {
                    tex.SetPixel(x, y, clear);
                    continue;
                }

                bool isBorder = x < 7 || x >= size - 7 || y < 7 || y >= size - 7;
                bool isCenterChip = x >= 20 && x < 44 && y >= 20 && y < 44;
                bool isPinH = (y == 24 || y == 32 || y == 40) && ((x >= 13 && x < 20) || (x >= 44 && x < 51));
                bool isPinV = (x == 24 || x == 32 || x == 40) && ((y >= 13 && y < 20) || (y >= 44 && y < 51));

                if (isBorder) tex.SetPixel(x, y, border);
                else if (isCenterChip || isPinH || isPinV) tex.SetPixel(x, y, chip);
                else tex.SetPixel(x, y, bg);
            }
        }

        tex.Apply();
        _iconSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        return _iconSprite;
    }

    [HarmonyPatch(typeof(OS), nameof(OS.OnStartup))]
    private static class OsOnStartupPatch
    {
        private static void Postfix(OS __instance)
        {
            try
            {
                TryAttachDesktopIcon(__instance);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError($"RigDesigner OS.OnStartup failed: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(OS), nameof(OS.OnOpenStartMenu))]
    private static class OsOnOpenStartMenuPatch
    {
        private static void Postfix(OS __instance)
        {
            try
            {
                TryAttachStartMenuItem(__instance);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError($"RigDesigner OS.OnOpenStartMenu failed: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(OSProgramDesc), nameof(OSProgramDesc.m_uiName), MethodType.Getter)]
    private static class ProgramDescUiNamePatch
    {
        private static bool Prefix(OSProgramDesc __instance, ref string __result)
        {
            if (__instance != null && __instance.m_id == ProgramId)
            {
                __result = ProgramTitle;
                return false;
            }
            return true;
        }
    }
}
