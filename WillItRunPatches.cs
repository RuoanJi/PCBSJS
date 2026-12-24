using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PCBSJS;

internal static class WillItRunPatches
{
    private sealed class WillItRunUiState
    {
        public Button CopyButton;
        public Image CopyButtonBg;
        public Text CopyButtonLabel;
        public ProgramRequirementsDesc CurrentDesc;
    }

    private static readonly Dictionary<WillItRunApp, WillItRunUiState> AppStates = new();

    private static readonly FieldInfo TabsField = AccessTools.Field(typeof(WillItRunApp), "m_tabs");
    private static readonly FieldInfo TabDescField = AccessTools.Field(typeof(WillItRunTab), "m_desc");

    private static readonly Color CopyBtnColor = new(0.11f, 0.62f, 0.45f, 1f);
    private static readonly Color CopiedBtnColor = new(0.16f, 0.72f, 0.36f, 1f);

    public static void InitializeExisting()
    {
        foreach (WillItRunApp app in UnityEngine.Object.FindObjectsOfType<WillItRunApp>())
        {
            if (app == null || !app.gameObject.activeInHierarchy)
            {
                continue;
            }

            ProgramRequirementsDesc activeDesc = FindActiveTabDesc(app);
            if (activeDesc != null)
            {
                UpdateForDesc(app, activeDesc);
            }
        }
    }

    public static void Cleanup()
    {
        foreach (KeyValuePair<WillItRunApp, WillItRunUiState> kv in AppStates)
        {
            if (kv.Value?.CopyButton != null)
            {
                UnityEngine.Object.Destroy(kv.Value.CopyButton.gameObject);
            }
        }
        AppStates.Clear();
    }

    private static ProgramRequirementsDesc FindActiveTabDesc(WillItRunApp app)
    {
        if (app == null || TabsField?.GetValue(app) is not List<WillItRunTab> tabs)
        {
            return null;
        }

        WillItRunTab fallback = null;
        foreach (WillItRunTab tab in tabs)
        {
            if (tab == null) continue;
            if (fallback == null) fallback = tab;
            if (tab.m_selected != null && tab.m_selected.activeSelf)
            {
                return TabDescField?.GetValue(tab) as ProgramRequirementsDesc;
            }
        }

        return fallback != null ? TabDescField?.GetValue(fallback) as ProgramRequirementsDesc : null;
    }

    private static void UpdateForDesc(WillItRunApp app, ProgramRequirementsDesc desc)
    {
        if (app == null || app.m_resultPage == null || desc == null)
        {
            return;
        }

        WillItRunUiState state = EnsureCopyButton(app);
        if (state == null)
        {
            return;
        }

        state.CurrentDesc = desc;
        ResetCopyButtonVisual(state);
    }

    private static WillItRunUiState EnsureCopyButton(WillItRunApp app)
    {
        if (AppStates.TryGetValue(app, out WillItRunUiState existing) && existing.CopyButton != null)
        {
            return existing;
        }

        WillItRunUiState state = new();
        AppStates[app] = state;

        Transform resultRoot = app.m_resultPage.transform;
        Button backBtn = FindBackButton(app);
        Transform parent = backBtn != null && backBtn.transform.parent != null ? backBtn.transform.parent : resultRoot;

        Font font = backBtn != null
            ? (backBtn.GetComponentInChildren<Text>(true)?.font ?? UiHelper.GetFont(resultRoot))
            : UiHelper.GetFont(resultRoot);
        int fontSize = backBtn != null
            ? Mathf.Clamp(backBtn.GetComponentInChildren<Text>(true)?.fontSize ?? 16, 13, 20)
            : 16;

        Button copyBtn = UiHelper.CreateButton(
            "PCBSJS_CopySpecBtn",
            parent,
            "Copy Spec",
            CopyBtnColor,
            Color.white,
            fontSize,
            () => OnCopyClicked(state),
            font,
            track: true);

        RectTransform copyRt = copyBtn.GetComponent<RectTransform>();
        if (backBtn != null && backBtn.transform is RectTransform backRt)
        {
            copyRt.anchorMin = backRt.anchorMin;
            copyRt.anchorMax = backRt.anchorMax;
            copyRt.pivot = backRt.pivot;

            float backWidth = backRt.rect.width > 10f ? backRt.rect.width : Mathf.Abs(backRt.sizeDelta.x);
            float backHeight = backRt.rect.height > 10f ? backRt.rect.height : Mathf.Abs(backRt.sizeDelta.y);
            float btnWidth = Mathf.Max(backWidth, 136f);
            float btnHeight = backHeight > 10f ? backHeight : 34f;

            bool sameAnchorX = Mathf.Approximately(backRt.anchorMin.x, backRt.anchorMax.x);
            bool sameAnchorY = Mathf.Approximately(backRt.anchorMin.y, backRt.anchorMax.y);

            if (sameAnchorX && sameAnchorY)
            {
                copyRt.sizeDelta = new Vector2(btnWidth, btnHeight);
                float backLeftX = backRt.anchoredPosition.x - backRt.pivot.x * backWidth;
                float copyPosX = backLeftX - 12f - (1f - copyRt.pivot.x) * btnWidth;
                copyRt.anchoredPosition = new Vector2(copyPosX, backRt.anchoredPosition.y);
            }
            else
            {
                copyRt.anchorMin = new Vector2(1f, 1f);
                copyRt.anchorMax = new Vector2(1f, 1f);
                copyRt.pivot = new Vector2(1f, 1f);
                copyRt.sizeDelta = new Vector2(btnWidth, btnHeight);
                copyRt.anchoredPosition = new Vector2(-(backWidth + 36f), -24f);
            }
        }
        else
        {
            copyRt.anchorMin = new Vector2(1f, 1f);
            copyRt.anchorMax = new Vector2(1f, 1f);
            copyRt.pivot = new Vector2(1f, 1f);
            copyRt.sizeDelta = new Vector2(140f, 34f);
            copyRt.anchoredPosition = new Vector2(-180f, -24f);
        }

        state.CopyButton = copyBtn;
        state.CopyButtonBg = copyBtn.GetComponent<Image>();
        state.CopyButtonLabel = copyBtn.GetComponentInChildren<Text>(true);
        return state;
    }

    private static Button FindBackButton(WillItRunApp app)
    {
        if (app == null || app.m_resultPage == null)
        {
            return null;
        }

        Button[] buttons = app.m_resultPage.GetComponentsInChildren<Button>(true);
        Button fallback = null;
        foreach (Button btn in buttons)
        {
            if (btn == null || btn.name.StartsWith("PCBSJS_", StringComparison.Ordinal))
            {
                continue;
            }

            if (app.m_tabContainer != null && btn.transform.IsChildOf(app.m_tabContainer))
            {
                continue;
            }

            if (app.m_results != null && btn.transform.IsChildOf(app.m_results))
            {
                continue;
            }

            if (fallback == null)
            {
                fallback = btn;
            }

            Text txt = btn.GetComponentInChildren<Text>(true);
            if (txt != null && !string.IsNullOrEmpty(txt.text) &&
                txt.text.IndexOf("Back", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return btn;
            }
        }

        return fallback;
    }

    private static void OnCopyClicked(WillItRunUiState state)
    {
        if (state == null || state.CurrentDesc == null)
        {
            return;
        }

        WillItRunSpecSnapshot snapshot = WillItRunSpecSnapshot.FromDesc(state.CurrentDesc);
        if (snapshot == null)
        {
            return;
        }

        ShoppingListStore.SetCopiedWillItRunSpec(snapshot);

        if (state.CopyButtonLabel != null)
        {
            state.CopyButtonLabel.text = "Copied!";
        }
        if (state.CopyButtonBg != null)
        {
            state.CopyButtonBg.color = CopiedBtnColor;
        }
    }

    private static void ResetCopyButtonVisual(WillItRunUiState state)
    {
        if (state == null)
        {
            return;
        }

        if (state.CopyButtonLabel != null)
        {
            state.CopyButtonLabel.text = "Copy Spec";
        }
        if (state.CopyButtonBg != null)
        {
            state.CopyButtonBg.color = CopyBtnColor;
        }
    }

    // --- Harmony Patches ---

    [HarmonyPatch(typeof(WillItRunApp), nameof(WillItRunApp.ShowIndividualResult))]
    private static class ShowIndividualResultPatch
    {
        private static void Postfix(WillItRunApp __instance, ProgramRequirementsDesc desc)
        {
            UpdateForDesc(__instance, desc);
        }
    }
}
