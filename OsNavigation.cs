using System.Linq;
using UnityEngine;

namespace PCBSJS;

public static class OsNavigation
{
    private static string _pendingPartId;
    private static PartDesc.ShopID _pendingShopId = PartDesc.ShopID.PartsShop;

    public static OSProgramDesc FindShopProgram(PartDesc.ShopID preferredShopId = PartDesc.ShopID.PartsShop)
    {
        var programs = PartsDatabase.GetAllPrograms();
        if (programs == null)
        {
            return null;
        }

        OSProgramDesc preferred = programs.FirstOrDefault(p =>
        {
            if (p == null || p.m_panel == null) return false;
            ShopHeader header = p.m_panel.GetComponentInChildren<ShopHeader>(true);
            return header != null && header.m_shopID == preferredShopId;
        });

        if (preferred != null)
        {
            return preferred;
        }

        return programs.FirstOrDefault(p =>
            p != null && p.m_panel != null && p.m_panel.GetComponentInChildren<ShopHeader>(true) != null);
    }

    public static OSProgramDesc FindEmailProgram()
    {
        var programs = PartsDatabase.GetAllPrograms();
        if (programs == null)
        {
            return null;
        }

        return programs.FirstOrDefault(p =>
            p != null && p.m_panel != null && p.m_panel.GetComponentInChildren<EmailApp>(true) != null);
    }

    public static void OpenShopForJob(OS os, Job job)
    {
        if (os == null || job == null)
        {
            return;
        }

        ShoppingListStore.ActiveTargetJobId = job.GetId();
        _pendingPartId = null;

        OSProgramDesc shopDesc = FindShopProgram(PartDesc.ShopID.PartsShop);
        if (shopDesc == null)
        {
            Plugin.Logger?.LogWarning("Could not find Shop OSProgramDesc.");
            return;
        }

        os.Launch(shopDesc);
        ShopAppPatches.RefreshAllShopBars();
    }

    public static void OpenShopToPart(OS os, Job job, PartDesc part)
    {
        if (os == null || part == null)
        {
            return;
        }

        if (job != null && ShoppingListStore.IsActiveJob(job))
        {
            ShoppingListStore.ActiveTargetJobId = job.GetId();
        }

        PartDesc.ShopID targetShopId = PartDesc.s_waterCoolingTypes.Contains(part.m_type)
            ? PartDesc.ShopID.WaterShop
            : PartDesc.ShopID.PartsShop;

        OSProgramDesc shopDesc = FindShopProgram(targetShopId);
        if (shopDesc == null)
        {
            Plugin.Logger?.LogWarning("Could not find Shop OSProgramDesc.");
            return;
        }

        _pendingPartId = part.m_id;
        _pendingShopId = targetShopId;

        os.Launch(shopDesc);

        // If the Shop is already instantiated and started, navigate immediately
        Shop openShop = os.GetComponentsInChildren<Shop>(true)
            .FirstOrDefault(s => s != null && ShopAppPatches.GetShopId(s) == targetShopId);
        if (openShop != null && openShop.m_shopItemPage != null && openShop.m_itemList != null)
        {
            _pendingPartId = null;
            ShopAppPatches.RefreshAllShopBars();
            ShopAppPatches.ShowPartInShop(openShop, part.m_id);
        }
    }

    public static string ConsumePendingPartForShop(PartDesc.ShopID shopId)
    {
        if (string.IsNullOrEmpty(_pendingPartId) || _pendingShopId != shopId)
        {
            return null;
        }

        string partId = _pendingPartId;
        _pendingPartId = null;
        return partId;
    }

    public static void OpenEmailForJob(OS os, int jobId)
    {
        if (os == null)
        {
            return;
        }

        OSProgramDesc emailDesc = FindEmailProgram();
        if (emailDesc == null)
        {
            Plugin.Logger?.LogWarning("Could not find Email OSProgramDesc.");
            return;
        }

        os.Launch(emailDesc);

        EmailApp emailApp = os.GetComponentInChildren<EmailApp>(true);
        if (emailApp != null)
        {
            EmailAppPatches.FocusJob(emailApp, jobId);
        }
    }

    public static void OpenRigDesigner(OS os, Job job = null)
    {
        if (os == null)
        {
            return;
        }

        RigDesignRequest req = job != null ? RigDesignRequest.FromJob(job) : new RigDesignRequest();
        RigDesignerApp.SetPendingRequest(req);

        OSProgramDesc desc = RigDesignerOsPatches.GetOrCreateProgramDesc();
        os.Launch(desc);

        // If already open and started, apply the new request immediately
        RigDesignerApp openApp = os.GetComponentInChildren<RigDesignerApp>(true);
        if (openApp != null)
        {
            openApp.ApplyRequestAndSolve(req);
        }
    }
}
