using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace PCBSJS;

internal static class ShopAppPatches
{
    private class ShopBarState
    {
        public GameObject BarRoot;
        public Text TargetButtonText;
        public Button OpenJobButton;
        public GameObject DropdownPanel;
    }

    private static readonly Dictionary<Shop, ShopBarState> ShopBars = new();

    private static readonly FieldInfo TrolleyField = AccessTools.Field(typeof(Shop), "m_trolley");
    private static readonly FieldInfo DeliveryField = AccessTools.Field(typeof(Shop), "m_delivery");
    private static readonly FieldInfo ShopIdField = AccessTools.Field(typeof(Shop), "m_shopID");
    private static readonly FieldInfo CheckoutRowsField = AccessTools.Field(typeof(Shop), "m_checkoutRows");
    private static readonly MethodInfo DoUpdateTrolleyMethod = AccessTools.Method(typeof(Shop), "DoUpdateTrolley");

    private static readonly Color BarBgColor = new(0.11f, 0.16f, 0.24f, 0.96f);
    private static readonly Color DropdownBgColor = new(0.14f, 0.20f, 0.30f, 0.98f);
    private static readonly Color SelectorBtnColor = new(0.18f, 0.30f, 0.48f, 1f);
    private static readonly Color LinkBtnColor = new(0.11f, 0.55f, 0.82f, 1f);
    private static readonly Color CheckoutLinkTextColor = new(0.08f, 0.45f, 0.80f, 1f);

    public static void InitializeExisting()
    {
        ShoppingListStore.OnChanged -= RefreshAllShopBars;
        ShoppingListStore.OnChanged += RefreshAllShopBars;

        foreach (Shop shop in Object.FindObjectsOfType<Shop>())
        {
            if (shop != null && shop.gameObject.activeInHierarchy)
            {
                EnsureShopBar(shop);
                RefreshShopBar(shop);
                if (CanConstructCheckout(shop))
                {
                    PruneNullCheckoutRows(shop);
                    try { shop.ConstructCheckout(); }
                    catch (System.Exception ex) { Plugin.Logger?.LogWarning($"Shop.ConstructCheckout skipped: {ex.Message}"); }
                }
            }
        }
    }

    public static void Cleanup()
    {
        ShoppingListStore.OnChanged -= RefreshAllShopBars;
        foreach (Shop shop in Object.FindObjectsOfType<Shop>())
        {
            if (shop != null && CheckoutRowsField?.GetValue(shop) is List<Component> checkoutRows)
            {
                checkoutRows.RemoveAll(c => c == null || c.gameObject == null || c.gameObject.name == "PCBSJS_CheckoutJobSubRow");
            }
        }
        ShopBars.Clear();
    }

    private static void PruneNullCheckoutRows(Shop shop)
    {
        if (shop != null && CheckoutRowsField?.GetValue(shop) is List<Component> checkoutRows)
        {
            checkoutRows.RemoveAll(c => c == null);
        }
    }

    public static void RefreshAllShopBars()
    {
        foreach (Shop shop in Object.FindObjectsOfType<Shop>())
        {
            if (shop != null && shop.gameObject.activeInHierarchy)
            {
                EnsureShopBar(shop);
                RefreshShopBar(shop);
                if (CanConstructCheckout(shop))
                {
                    try { shop.ConstructCheckout(); }
                    catch (System.Exception ex) { Plugin.Logger?.LogWarning($"Shop.ConstructCheckout skipped: {ex.Message}"); }
                }
            }
        }
    }

    private static bool CanConstructCheckout(Shop shop)
    {
        return shop != null
            && shop.m_checkoutList != null
            && shop.m_checkoutList.gameObject.activeInHierarchy
            && shop.m_itemList != null
            && TrolleyField?.GetValue(shop) != null;
    }

    public static PartDesc.ShopID GetShopId(Shop shop)
    {
        if (shop == null || ShopIdField == null) return PartDesc.ShopID.PartsShop;
        return (PartDesc.ShopID)ShopIdField.GetValue(shop);
    }

    public static int GetPartCartQuantity(PartDesc part)
    {
        if (part == null) return 0;
        CareerStatus career = CareerStatus.Get();
        if (career == null) return 0;

        PartDesc.ShopID shopId = PartDesc.s_waterCoolingTypes.Contains(part.m_type)
            ? PartDesc.ShopID.WaterShop
            : PartDesc.ShopID.PartsShop;

        List<ShopEntry> trolley = career.GetShopTrolley(shopId);
        if (trolley == null) return 0;
        return trolley.Count(e => e?.m_part != null && e.m_part.m_id == part.m_id);
    }

    public static bool AddPartToCartForJob(int jobId, PartDesc part, int quantity = 1)
    {
        if (part == null || quantity <= 0 || !part.m_inShop || part.IsOneTimePurchase())
        {
            return false;
        }

        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            return false;
        }

        PartDesc.ShopID shopId = PartDesc.s_waterCoolingTypes.Contains(part.m_type)
            ? PartDesc.ShopID.WaterShop
            : PartDesc.ShopID.PartsShop;

        List<ShopEntry> trolley = career.GetShopTrolley(shopId);
        if (trolley == null)
        {
            return false;
        }

        ShopEntry entry = trolley.FirstOrDefault(e => e?.m_part != null && e.m_part.m_id == part.m_id);
        if (entry == null)
        {
            foreach (Shop openShop in Object.FindObjectsOfType<Shop>())
            {
                if (openShop != null && GetShopId(openShop) == shopId)
                {
                    entry = openShop.GetPartsForSale()?.FirstOrDefault(e => e?.m_part != null && e.m_part.m_id == part.m_id);
                    if (entry != null) break;
                }
            }
        }
        entry ??= new ShopEntry(part);

        for (int i = 0; i < quantity; i++)
        {
            trolley.Add(entry);
            if (jobId != 0)
            {
                ShoppingListStore.AddToCart(jobId, part.m_id, part.m_price);
            }
        }

        NormalizeTrolleyEntries(trolley);

        foreach (Shop openShop in Object.FindObjectsOfType<Shop>())
        {
            if (openShop != null && openShop.gameObject.activeInHierarchy && GetShopId(openShop) == shopId)
            {
                DoUpdateTrolleyMethod?.Invoke(openShop, null);
            }
        }

        return true;
    }

    public static int RemovePartFromCart(string partId, int quantity = 1)
    {
        if (string.IsNullOrEmpty(partId) || quantity <= 0)
        {
            return 0;
        }

        CareerStatus career = CareerStatus.Get();
        if (career == null)
        {
            return 0;
        }

        PartDesc part = PartsDatabase.GetDesc(partId);
        PartDesc.ShopID primaryShopId = part != null && PartDesc.s_waterCoolingTypes.Contains(part.m_type)
            ? PartDesc.ShopID.WaterShop
            : PartDesc.ShopID.PartsShop;
        PartDesc.ShopID fallbackShopId = primaryShopId == PartDesc.ShopID.WaterShop
            ? PartDesc.ShopID.PartsShop
            : PartDesc.ShopID.WaterShop;

        int removed = 0;
        foreach (PartDesc.ShopID shopId in new[] { primaryShopId, fallbackShopId })
        {
            if (removed >= quantity)
            {
                break;
            }

            List<ShopEntry> trolley = career.GetShopTrolley(shopId);
            if (trolley == null || trolley.Count == 0)
            {
                continue;
            }

            int removedFromThisShop = 0;
            for (int i = trolley.Count - 1; i >= 0 && removed < quantity; i--)
            {
                if (trolley[i]?.m_part != null && trolley[i].m_part.m_id == partId)
                {
                    trolley.RemoveAt(i);
                    removed++;
                    removedFromThisShop++;
                }
            }

            if (removedFromThisShop > 0)
            {
                foreach (Shop openShop in Object.FindObjectsOfType<Shop>())
                {
                    if (openShop != null && openShop.gameObject.activeInHierarchy && GetShopId(openShop) == shopId)
                    {
                        DoUpdateTrolleyMethod?.Invoke(openShop, null);
                    }
                }
            }
        }

        return removed;
    }

    private static void NormalizeTrolleyEntries(List<ShopEntry> trolley)
    {
        if (trolley == null || trolley.Count <= 1)
        {
            return;
        }

        Dictionary<string, ShopEntry> canonical = new();
        for (int i = 0; i < trolley.Count; i++)
        {
            ShopEntry e = trolley[i];
            if (e?.m_part == null || string.IsNullOrEmpty(e.m_part.m_id))
            {
                continue;
            }

            if (canonical.TryGetValue(e.m_part.m_id, out ShopEntry existing))
            {
                trolley[i] = existing;
            }
            else
            {
                canonical[e.m_part.m_id] = e;
            }
        }
    }

    private static bool IsPartsOrWaterShop(Shop shop)
    {
        PartDesc.ShopID id = GetShopId(shop);
        return id == PartDesc.ShopID.PartsShop || id == PartDesc.ShopID.WaterShop;
    }

    public static void ShowPartInShop(Shop shop, string partId)
    {
        if (shop == null || string.IsNullOrEmpty(partId))
        {
            return;
        }

        PartDesc part = PartsDatabase.GetDesc(partId);
        if (part == null)
        {
            return;
        }

        ShopEntry entry = null;
        foreach (ShopEntry candidate in shop.GetPartsForSale())
        {
            if (candidate?.m_part != null && candidate.m_part.m_id == partId)
            {
                entry = candidate;
                break;
            }
        }

        entry ??= new ShopEntry(part);
        shop.ShowItemPage(entry);
        RefreshShopBar(shop);
    }

    private static ShopBarState EnsureShopBar(Shop shop)
    {
        if (shop == null || !IsPartsOrWaterShop(shop))
        {
            return null;
        }

        if (ShopBars.TryGetValue(shop, out ShopBarState existing) && existing.BarRoot != null)
        {
            return existing;
        }

        ShopBarState state = new();
        ShopBars[shop] = state;

        Font font = UiHelper.GetFont(shop.transform);

        // Floating sleek bar docked at the top-center of the Shop window
        GameObject bar = UiHelper.CreateUIObject("PCBSJS_ShopJobBar", shop.transform);
        UiHelper.AddImage(bar, BarBgColor);

        RectTransform barRt = bar.GetComponent<RectTransform>();
        barRt.anchorMin = new Vector2(0.24f, 1f);
        barRt.anchorMax = new Vector2(0.76f, 1f);
        barRt.pivot = new Vector2(0.5f, 1f);
        barRt.sizeDelta = new Vector2(0f, 34f);
        barRt.anchoredPosition = new Vector2(0f, -4f);

        HorizontalLayoutGroup hlg = bar.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(10, 8, 4, 4);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;

        Text label = UiHelper.CreateText("Label", bar.transform, "Buying for:", 13, new Color(0.82f, 0.88f, 0.96f, 1f),
            TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
        LayoutElement labelLe = label.gameObject.AddComponent<LayoutElement>();
        labelLe.preferredWidth = 76f;

        Button selectorBtn = UiHelper.CreateButton("TargetJobBtn", bar.transform, "General (No Job) ▾",
            SelectorBtnColor, Color.white, 13, () => ToggleDropdown(shop, state), font, track: false);
        LayoutElement selLe = selectorBtn.gameObject.AddComponent<LayoutElement>();
        selLe.flexibleWidth = 1f;

        Button openJobBtn = UiHelper.CreateButton("OpenJobBtn", bar.transform, "Open Job ↗",
            LinkBtnColor, Color.white, 12, () =>
            {
                if (ShoppingListStore.ActiveTargetJobId.HasValue)
                {
                    OS os = shop.GetComponentInParent<OS>();
                    OsNavigation.OpenEmailForJob(os, ShoppingListStore.ActiveTargetJobId.Value);
                }
            }, font, track: false);
        LayoutElement openLe = openJobBtn.gameObject.AddComponent<LayoutElement>();
        openLe.preferredWidth = 86f;

        // Dropdown container
        GameObject dropdown = UiHelper.CreateUIObject("PCBSJS_ShopJobDropdown", shop.transform);
        UiHelper.AddImage(dropdown, DropdownBgColor);
        RectTransform ddRt = dropdown.GetComponent<RectTransform>();
        ddRt.anchorMin = new Vector2(0.24f, 1f);
        ddRt.anchorMax = new Vector2(0.76f, 1f);
        ddRt.pivot = new Vector2(0.5f, 1f);
        ddRt.anchoredPosition = new Vector2(0f, -40f);

        VerticalLayoutGroup ddVlg = dropdown.AddComponent<VerticalLayoutGroup>();
        ddVlg.padding = new RectOffset(6, 6, 6, 6);
        ddVlg.spacing = 4f;
        ddVlg.childControlWidth = true;
        ddVlg.childControlHeight = true;
        ddVlg.childForceExpandWidth = true;
        ddVlg.childForceExpandHeight = false;

        ContentSizeFitter ddCsf = dropdown.AddComponent<ContentSizeFitter>();
        ddCsf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        dropdown.SetActive(false);

        state.BarRoot = bar;
        state.TargetButtonText = selectorBtn.GetComponentInChildren<Text>();
        state.OpenJobButton = openJobBtn;
        state.DropdownPanel = dropdown;

        bar.transform.SetAsLastSibling();
        dropdown.transform.SetAsLastSibling();
        return state;
    }

    private static void RefreshShopBar(Shop shop)
    {
        if (shop == null || !ShopBars.TryGetValue(shop, out ShopBarState state) || state.BarRoot == null)
        {
            return;
        }

        int? targetId = ShoppingListStore.ActiveTargetJobId;
        Job targetJob = targetId.HasValue ? ShoppingListStore.FindJobById(targetId.Value) : null;
        if (targetJob == null || !ShoppingListStore.IsActiveJob(targetJob))
        {
            ShoppingListStore.ActiveTargetJobId = null;
            state.TargetButtonText.text = "General (No Job)  ▾";
            state.OpenJobButton.gameObject.SetActive(false);
        }
        else
        {
            int planned = ShoppingListStore.GetPlannedCostForJob(targetJob.GetId());
            int budget = targetJob.GetBudget();
            string budgetSuffix = budget > 0 ? $"  (${planned}/${budget})" : string.Empty;
            state.TargetButtonText.text = $"{ShoppingListStore.GetJobShortLabel(targetJob)}{budgetSuffix}  ▾";
            state.OpenJobButton.gameObject.SetActive(true);
        }

        state.BarRoot.transform.SetAsLastSibling();
        if (state.DropdownPanel != null && state.DropdownPanel.activeSelf)
        {
            state.DropdownPanel.transform.SetAsLastSibling();
        }
    }

    private static void ToggleDropdown(Shop shop, ShopBarState state)
    {
        if (state?.DropdownPanel == null)
        {
            return;
        }

        bool show = !state.DropdownPanel.activeSelf;
        if (!show)
        {
            state.DropdownPanel.SetActive(false);
            return;
        }

        // Rebuild options
        for (int i = state.DropdownPanel.transform.childCount - 1; i >= 0; i--)
        {
            Object.Destroy(state.DropdownPanel.transform.GetChild(i).gameObject);
        }

        Font font = UiHelper.GetFont(shop.transform);

        AddDropdownOption(state.DropdownPanel.transform, "General (No Job)", !ShoppingListStore.ActiveTargetJobId.HasValue, font, () =>
        {
            ShoppingListStore.ActiveTargetJobId = null;
            state.DropdownPanel.SetActive(false);
            RefreshAllShopBars();
        });

        foreach (Job job in ShoppingListStore.GetActiveJobs())
        {
            int jobId = job.GetId();
            int planned = ShoppingListStore.GetPlannedCostForJob(jobId);
            int budget = job.GetBudget();
            string label = budget > 0
                ? $"{ShoppingListStore.GetJobShortLabel(job)}  —  Budget ${planned}/${budget}"
                : ShoppingListStore.GetJobShortLabel(job);

            bool selected = ShoppingListStore.ActiveTargetJobId == jobId;
            AddDropdownOption(state.DropdownPanel.transform, label, selected, font, () =>
            {
                ShoppingListStore.ActiveTargetJobId = jobId;
                state.DropdownPanel.SetActive(false);
                RefreshAllShopBars();
            });
        }

        state.DropdownPanel.SetActive(true);
        state.DropdownPanel.transform.SetAsLastSibling();
        LayoutRebuilder.ForceRebuildLayoutImmediate(state.DropdownPanel.GetComponent<RectTransform>());
    }

    private static void AddDropdownOption(Transform parent, string label, bool selected, Font font, UnityEngine.Events.UnityAction onClick)
    {
        Color bg = selected ? LinkBtnColor : new Color(0.20f, 0.28f, 0.40f, 1f);
        Button btn = UiHelper.CreateButton("Option", parent, label, bg, Color.white, 13, onClick, font, track: false);
        LayoutElement le = btn.gameObject.AddComponent<LayoutElement>();
        le.preferredHeight = 28f;
    }

    private static void AttachCheckoutJobLinks(CheckoutRow row, ShopEntry entry)
    {
        if (row == null || entry?.m_part == null || row.transform.parent == null)
        {
            return;
        }

        List<KeyValuePair<int, int>> jobLinks = ShoppingListStore.GetJobsForCartPart(entry.m_part.m_id);
        if (jobLinks.Count == 0)
        {
            return;
        }

        Font font = UiHelper.GetFont(row.transform);

        // Insert a dedicated slim sub-row directly underneath this CheckoutRow in m_checkoutList.content
        GameObject subRow = UiHelper.CreateUIObject("PCBSJS_CheckoutJobSubRow", row.transform.parent);
        subRow.transform.SetSiblingIndex(row.transform.GetSiblingIndex() + 1);
        UiHelper.AddImage(subRow, new Color(0.95f, 0.97f, 0.99f, 1f));

        RectTransform rowRt = row.transform as RectTransform;
        RectTransform subRowRt = subRow.GetComponent<RectTransform>();
        subRowRt.anchorMin = new Vector2(0f, 1f);
        subRowRt.anchorMax = new Vector2(1f, 1f);
        subRowRt.pivot = new Vector2(0.5f, 1f);
        subRowRt.sizeDelta = new Vector2(rowRt != null && rowRt.rect.width > 0f ? rowRt.rect.width : 700f, 28f);

        LayoutElement subRowLe = subRow.AddComponent<LayoutElement>();
        subRowLe.preferredHeight = 28f;
        subRowLe.minHeight = 28f;

        HorizontalLayoutGroup hlg = subRow.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(160, 16, 3, 3);
        hlg.spacing = 6f;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;

        Text prefix = UiHelper.CreateText("ForLabel", subRow.transform, "For:", 13, new Color(0.32f, 0.38f, 0.46f, 1f),
            TextAnchor.MiddleLeft, FontStyle.Bold, font, track: false);
        LayoutElement preLe = prefix.gameObject.AddComponent<LayoutElement>();
        preLe.preferredWidth = 34f;

        foreach (KeyValuePair<int, int> link in jobLinks)
        {
            int jobId = link.Key;
            int qty = link.Value;
            Job job = ShoppingListStore.FindJobById(jobId);
            string jobLabel = job != null ? ShoppingListStore.GetJobShortLabel(job) : $"Job #{jobId}";
            string linkText = qty > 1 ? $"{jobLabel} (x{qty}) ↗" : $"{jobLabel} ↗";

            Button linkBtn = UiHelper.CreateButton($"JobLink_{jobId}", subRow.transform, linkText,
                new Color(0.84f, 0.92f, 0.99f, 1f), CheckoutLinkTextColor, 13, () =>
                {
                    OS os = row.GetComponentInParent<OS>();
                    OsNavigation.OpenEmailForJob(os, jobId);
                }, font, track: false);

            LayoutElement linkLe = linkBtn.gameObject.AddComponent<LayoutElement>();
            linkLe.preferredWidth = Mathf.Clamp(linkText.Length * 8.2f + 18f, 100f, 240f);
            linkLe.preferredHeight = 22f;
        }

        // Register in Shop.m_checkoutRows so Shop.ClearItems() automatically destroys it on refresh
        Shop shop = row.GetComponentInParent<Shop>();
        if (shop != null && CheckoutRowsField?.GetValue(shop) is List<Component> checkoutRows)
        {
            checkoutRows.Add(subRow.transform);
        }
    }

    // --- Harmony Patches ---

    [HarmonyPatch(typeof(Shop), "ClearItems")]
    private static class ShopClearItemsPatch
    {
        private static void Prefix(Shop __instance)
        {
            PruneNullCheckoutRows(__instance);
        }
    }

    [HarmonyPatch(typeof(Shop), "Start")]
    private static class ShopStartPatch
    {
        private static void Postfix(Shop __instance)
        {
            EnsureShopBar(__instance);
            RefreshShopBar(__instance);

            string pendingPartId = OsNavigation.ConsumePendingPartForShop(GetShopId(__instance));
            if (!string.IsNullOrEmpty(pendingPartId))
            {
                ShowPartInShop(__instance, pendingPartId);
            }
        }
    }

    [HarmonyPatch(typeof(Shop), nameof(Shop.AddItem))]
    private static class ShopAddItemPatch
    {
        private static void Postfix(Shop __instance, ShopEntry entry)
        {
            if (!IsPartsOrWaterShop(__instance) || entry?.m_part == null || entry.m_part.IsOneTimePurchase())
            {
                return;
            }

            if (ShoppingListStore.ActiveTargetJobId.HasValue)
            {
                ShoppingListStore.AddToCart(ShoppingListStore.ActiveTargetJobId.Value, entry.m_part.m_id, entry.m_cost);
            }
        }
    }

    [HarmonyPatch(typeof(Shop), nameof(Shop.RemoveItem))]
    private static class ShopRemoveItemPatch
    {
        private static void Postfix(Shop __instance, ShopEntry part)
        {
            if (!IsPartsOrWaterShop(__instance) || part?.m_part == null)
            {
                return;
            }

            ShoppingListStore.RemoveOneFromCart(part.m_part.m_id);
        }
    }

    [HarmonyPatch(typeof(Shop), nameof(Shop.OnBuy))]
    private static class ShopOnBuyPatch
    {
        private sealed class BuySnapshot
        {
            public int TrolleyCountBefore;
            public int DeliveryDays;
            public bool SameDay;
        }

        private static void Prefix(Shop __instance, out BuySnapshot __state)
        {
            __state = null;
            if (!IsPartsOrWaterShop(__instance)) return;

            List<ShopEntry> trolley = TrolleyField?.GetValue(__instance) as List<ShopEntry>;
            DeliveryOption delivery = DeliveryField?.GetValue(__instance) as DeliveryOption;
            __state = new BuySnapshot
            {
                TrolleyCountBefore = trolley?.Count ?? 0,
                SameDay = __instance.m_forceSameDay || (delivery != null && delivery.m_minWorkingDays == 0 && delivery.m_maxWorkingDays == 0),
                DeliveryDays = delivery != null ? delivery.m_maxWorkingDays : 1
            };
        }

        private static void Postfix(Shop __instance, BuySnapshot __state)
        {
            if (__state == null || __state.TrolleyCountBefore <= 0) return;

            List<ShopEntry> trolley = TrolleyField?.GetValue(__instance) as List<ShopEntry>;
            if (trolley != null && trolley.Count == 0)
            {
                ShoppingListStore.OnCartPurchased(__state.DeliveryDays, __state.SameDay);
            }
        }
    }

    [HarmonyPatch(typeof(Shop), nameof(Shop.ConstructCheckout))]
    private static class ShopConstructCheckoutPatch
    {
        private static void Prefix(Shop __instance)
        {
            if (!IsPartsOrWaterShop(__instance)) return;
            if (TrolleyField?.GetValue(__instance) is List<ShopEntry> trolley)
            {
                NormalizeTrolleyEntries(trolley);
            }
        }
    }

    [HarmonyPatch(typeof(CheckoutRow), nameof(CheckoutRow.Init))]
    private static class CheckoutRowInitPatch
    {
        private static void Postfix(CheckoutRow __instance, ShopEntry entry)
        {
            AttachCheckoutJobLinks(__instance, entry);
        }
    }
}
