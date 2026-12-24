using HarmonyLib;
using UnityEngine;

namespace PCBSJS;

[HarmonyPatch(typeof(ComponentDust), nameof(ComponentDust.ReducePartInstanceDust))]
internal static class ComponentDustReducePatch
{
    private static void Prefix(ref float partReduceAmount)
    {
        float multiplier = Plugin.CompressedAirStrengthMultiplier;
        if (multiplier > 1f && partReduceAmount > 0f)
        {
            partReduceAmount *= multiplier;
        }
    }
}

[HarmonyPatch(typeof(ComponentDust), nameof(ComponentDust.IsDusty))]
internal static class ComponentDustCoveragePatch
{
    private const float BaseCoverageRate = 2f;
    private const float NeighborFalloff = 0.5f;

    private static void Postfix(
        ComponentDust __instance,
        Vector3 pos,
        bool reduce,
        float[] ___m_coverageValue,
        ref bool ___m_updateTex)
    {
        if (!reduce || ___m_coverageValue == null || ___m_coverageValue.Length == 0)
        {
            return;
        }

        float multiplier = Plugin.CompressedAirStrengthMultiplier;
        if (multiplier <= 1f)
        {
            return;
        }

        if (!__instance.GetCoverageTexPos(pos, out int centerX, out int centerY))
        {
            return;
        }

        int dim = Mathf.RoundToInt(Mathf.Sqrt(___m_coverageValue.Length));
        if (dim <= 0 || dim * dim != ___m_coverageValue.Length)
        {
            return;
        }

        // Original method already subtracted BaseCoverageRate * Time.deltaTime from the center cell.
        float extraCenterDelta = BaseCoverageRate * (multiplier - 1f) * Time.deltaTime;
        float neighborDelta = BaseCoverageRate * multiplier * NeighborFalloff * Time.deltaTime;

        bool changed = false;
        for (int dy = -1; dy <= 1; dy++)
        {
            int ny = centerY + dy;
            if (ny < 0 || ny >= dim)
            {
                continue;
            }

            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = centerX + dx;
                if (nx < 0 || nx >= dim)
                {
                    continue;
                }

                int idx = ny * dim + nx;
                float current = ___m_coverageValue[idx];
                if (current <= 0f)
                {
                    continue;
                }

                float delta = (dx == 0 && dy == 0) ? extraCenterDelta : neighborDelta;
                ___m_coverageValue[idx] = Mathf.Max(0f, current - delta);
                changed = true;
            }
        }

        if (changed)
        {
            ___m_updateTex = true;
        }
    }
}
