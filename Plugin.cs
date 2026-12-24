using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace PCBSJS;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static new ManualLogSource Logger;
    internal static InventorySortMode CurrentSortMode = InventorySortMode.Default;
    internal static float CompressedAirStrengthMultiplier => _compressedAirStrength != null ? Mathf.Max(1f, _compressedAirStrength.Value) : 5f;
    internal const string DefaultPreferredCaseId = "Case_bequiet_2"; // be quiet! Silent Base 600 (Black)
    internal static string PreferredCaseId
    {
        get => _preferredCaseId != null ? (_preferredCaseId.Value ?? "") : DefaultPreferredCaseId;
        set
        {
            if (_preferredCaseId != null)
            {
                _preferredCaseId.Value = value ?? "";
            }
        }
    }

    private static ConfigEntry<float> _compressedAirStrength;
    private static ConfigEntry<string> _preferredCaseId;
    private ConfigEntry<KeyboardShortcut> _toggleUiKey;
    private ConfigEntry<KeyboardShortcut> _defaultSortKey;
    private ConfigEntry<KeyboardShortcut> _newestSortKey;
    private ConfigEntry<KeyboardShortcut> _costAscSortKey;
    private ConfigEntry<KeyboardShortcut> _costDescSortKey;

    private Harmony _harmony;
    private bool _showUi;
    private Rect _windowRect = new Rect(40, 40, 420, 260);
    private string _loadedAt;

    private const int WindowId = 0x50434253; // "PCBS"

    private void Awake()
    {
        Logger = base.Logger;
        _loadedAt = DateTime.Now.ToString("HH:mm:ss");

        _toggleUiKey = Config.Bind("UI", "ToggleUIKey", new KeyboardShortcut(KeyCode.F8), "Toggle the PCBSJS in-game window.");
        _defaultSortKey = Config.Bind("Inventory", "DefaultSortKey", new KeyboardShortcut(KeyCode.F1), "Sort inventory by default.");
        _newestSortKey = Config.Bind("Inventory", "NewestSortKey", new KeyboardShortcut(KeyCode.F2), "Sort inventory by newest first.");
        _costAscSortKey = Config.Bind("Inventory", "CostAscSortKey", new KeyboardShortcut(KeyCode.F3), "Sort inventory by price ascending.");
        _costDescSortKey = Config.Bind("Inventory", "CostDescSortKey", new KeyboardShortcut(KeyCode.F4), "Sort inventory by price descending.");
        _compressedAirStrength = Config.Bind("Tools", "CompressedAirStrengthMultiplier", 5f, "Multiplier for compressed air dust removal speed and coverage radius (1 = vanilla, 5 = 5x stronger).");
        _preferredCaseId = Config.Bind("RigDesigner", "PreferredCaseId", DefaultPreferredCaseId, "Preferred case part ID for Rig Designer (empty = auto). Defaults to be quiet! Silent Base 600 (Black).");

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        _harmony.PatchAll(typeof(Plugin).Assembly);

        ShoppingListStore.TryLoadOnStartupOrHotReload();
        SafeInit("EmailAppPatches", EmailAppPatches.InitializeExisting);
        SafeInit("ShopAppPatches", ShopAppPatches.InitializeExisting);
        SafeInit("WillItRunPatches", WillItRunPatches.InitializeExisting);
        SafeInit("RigDesignerOsPatches", RigDesignerOsPatches.InitializeExisting);
        SafeInit("JobStatusPatches", JobStatusPatches.InitializeExisting);

        Logger.LogInfo($"{MyPluginInfo.PLUGIN_NAME} v{MyPluginInfo.PLUGIN_VERSION} loaded at {_loadedAt} (Press {_toggleUiKey.Value} to toggle UI, F6 to hot-reload via ScriptEngine).");
    }

    private static void SafeInit(string name, Action init)
    {
        try
        {
            init();
        }
        catch (Exception ex)
        {
            Logger?.LogError($"{name}.InitializeExisting failed: {ex}");
        }
    }

    private void Update()
    {
        if (_toggleUiKey.Value.IsDown())
        {
            _showUi = !_showUi;
        }

        if (_defaultSortKey.Value.IsDown())
        {
            CurrentSortMode = InventorySortMode.Default;
        }
        else if (_newestSortKey.Value.IsDown())
        {
            CurrentSortMode = InventorySortMode.NewestFirst;
        }
        else if (_costAscSortKey.Value.IsDown())
        {
            CurrentSortMode = InventorySortMode.PriceAsc;
        }
        else if (_costDescSortKey.Value.IsDown())
        {
            CurrentSortMode = InventorySortMode.PriceDesc;
        }
    }

    private void OnGUI()
    {
        if (!_showUi)
        {
            return;
        }

        _windowRect = GUI.Window(WindowId, _windowRect, DrawWindow, $"{MyPluginInfo.PLUGIN_NAME} v{MyPluginInfo.PLUGIN_VERSION} (Loaded {_loadedAt})");
    }

    private void DrawWindow(int id)
    {
        GUILayout.BeginVertical();

        GUILayout.Label($"Hot-reload ready (ScriptEngine: F6) | Toggle UI: {_toggleUiKey.Value}");
        GUILayout.Space(8);

        DrawCareerSummary();
        GUILayout.Space(8);
        DrawInventorySortControls();

        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Close"))
        {
            _showUi = false;
        }

        GUILayout.EndVertical();
        GUI.DragWindow(new Rect(0, 0, 10000, 24));
    }

    private static void DrawCareerSummary()
    {
        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            GUILayout.Label("Career: Not loaded (enter Career Mode to inspect jobs & inventory).");
            return;
        }

        int inventoryCount = career.GetInventory()?.Count() ?? 0;
        int activeJobs = career.GetJobs()?.Count(j =>
            j.GetStatus() == Job.Status.NEW ||
            j.GetStatus() == Job.Status.READ ||
            j.GetStatus() == Job.Status.IN_TRANSIT ||
            j.GetStatus() == Job.Status.ACCEPTED) ?? 0;

        GUILayout.Label($"Inventory parts: {inventoryCount}");
        GUILayout.Label($"Active jobs: {activeJobs}");
    }

    private static void DrawInventorySortControls()
    {
        GUILayout.Label($"Inventory Sort: {CurrentSortMode}");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Default (F1)")) CurrentSortMode = InventorySortMode.Default;
        if (GUILayout.Button("Newest (F2)")) CurrentSortMode = InventorySortMode.NewestFirst;
        if (GUILayout.Button("Price ↑ (F3)")) CurrentSortMode = InventorySortMode.PriceAsc;
        if (GUILayout.Button("Price ↓ (F4)")) CurrentSortMode = InventorySortMode.PriceDesc;
        GUILayout.EndHorizontal();
    }

    private void OnDestroy()
    {
        ShoppingListStore.SaveHotReloadSnapshot();
        EmailAppPatches.Cleanup();
        ShopAppPatches.Cleanup();
        WillItRunPatches.Cleanup();
        InventoryPatches.Cleanup();
        RigDesignerOsPatches.Cleanup();
        JobStatusPatches.Cleanup();
        UiHelper.DestroyAllTracked();

        _harmony?.UnpatchSelf();
        _harmony = null;
        _showUi = false;
        Logger?.LogInfo($"{MyPluginInfo.PLUGIN_NAME} unloaded cleanly.");
    }
}

public enum InventorySortMode
{
    Default = 0,
    NewestFirst = 1,
    PriceAsc = 2,
    PriceDesc = 3
}

[HarmonyPatch(typeof(CareerStatus), nameof(CareerStatus.GetInventory))]
internal static class InventorySortPatch
{
    private static IEnumerable<PartInstance> Postfix(IEnumerable<PartInstance> value)
    {
        if (value == null || Plugin.CurrentSortMode == InventorySortMode.Default)
        {
            return value;
        }

        PartInstance[] result = value.ToArray();
        return Plugin.CurrentSortMode switch
        {
            InventorySortMode.NewestFirst => result.Reverse(),
            InventorySortMode.PriceAsc => result.OrderBy(p => p.GetPart().m_price),
            InventorySortMode.PriceDesc => result.OrderByDescending(p => p.GetPart().m_price),
            _ => result
        };
    }
}
