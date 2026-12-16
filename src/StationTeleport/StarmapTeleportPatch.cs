using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace StationTeleport
{
    /// <summary>
    /// 星图里「点击星球 → 空间传送」。
    ///
    /// 原版沙盒模式（GameMain.sandboxToolsEnabled）下，在星图里选中某颗星球会出现「快速移动」按钮
    /// （<see cref="UIStarmap.fastTravelButton"/>，由 UIStarmap.UpdateCursorView 控制显隐），点击走原版
    /// StartFastTravelToPlanet（不消耗物品的沙盒瞬移）。
    ///
    /// 本 MOD 把它改成常规模式也可用：
    ///   · Postfix UIStarmap.UpdateCursorView：聚焦到非当前星球时始终显示该按钮（并改名为「空间传送」）；
    ///   · Prefix UIStarmap.OnFastTravelButtonClick：点击改走本 MOD 的空间通道传送
    ///     （机甲面前生成通道 → 加载目标星球/星系数据与影像 → 落地 → 扣除 1 个曲率聚焦透镜）。
    ///     目标星球有物流站就落到物流站旁；没有物流站就落到星球表面。
    /// </summary>
    [HarmonyPatch(typeof(UIStarmap))]
    internal static class StarmapTeleportPatch
    {
        private static UIStarmap _labelInstance;

        [HarmonyPatch("UpdateCursorView")]
        [HarmonyPostfix]
        private static void Postfix_UpdateCursorView(UIStarmap __instance)
        {
            try
            {
                if (__instance == null)
                    return;
                UIButton btn = __instance.fastTravelButton;
                if (btn == null || btn.gameObject == null)
                    return;

                Player p = GameMain.mainPlayer;
                PlanetData focus = __instance.focusPlanet != null ? __instance.focusPlanet.planet : null;
                // 兼容创世之书 / 星环：它们改写的原版星图快速移动也有各自的科技门槛
                // （创世之书=量子折跃，星环=坐标引擎 1934），按钮显隐跟随对应 MOD 的科技检查；
                // 没装兼容 MOD 时恒为 true（本 MOD 自己的空间传送随时可用）。
                bool show = focus != null && __instance.routeSelectMode == 0 &&
                            p != null && p.isAlive &&
                            focus != GameMain.localPlanet &&
                            !p.warping && !p.fastTravelling &&
                            !StationTeleport.IsPortalBusy &&
                            Compat.StarmapButtonVisible();

                if (btn.gameObject.activeSelf != show)
                    btn.gameObject.SetActive(show);

                if (show)
                {
                    if (btn.button != null)
                        btn.button.interactable = !StationTeleport.IsPortalBusy;
                    if (!ReferenceEquals(_labelInstance, __instance))
                    {
                        _labelInstance = __instance;
                        TryRenameLabel(btn);
                    }
                }
            }
            catch (Exception ex)
            {
                if (Time.frameCount % 600 == 0 && Plugin.Log != null)
                    Plugin.Log.LogWarning("星图传送按钮刷新异常: " + ex.Message);
            }
        }

        [HarmonyPatch("OnFastTravelButtonClick")]
        [HarmonyPrefix]
        private static bool Prefix_OnFastTravelButtonClick(UIStarmap __instance, int obj)
        {
            try
            {
                PlanetData planet = __instance != null && __instance.focusPlanet != null
                    ? __instance.focusPlanet.planet
                    : null;
                if (planet == null)
                    return true;   // 没聚焦星球时交回原版（原版也会直接 return）
                StationTeleport.OnPlanetTeleportClicked(planet);
                return false;      // 不让原版走不消耗物品的沙盒快速旅行
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("星图传送点击异常: " + ex);
                return false;
            }
        }

        /// <summary>把原版「快速移动」按钮的文字改成「空间传送」（只改一次，找不到文字就保持原样）。</summary>
        private static void TryRenameLabel(UIButton btn)
        {
            if (btn == null)
                return;
            string want = C.LStarmapBtn.Translate();
            if (string.IsNullOrEmpty(want) || want == C.LStarmapBtn)
                return;
            Text[] texts = btn.GetComponentsInChildren<Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                Text t = texts[i];
                if (t == null)
                    continue;
                string cur = t.text ?? "";
                if (cur.IndexOf("快速移动", StringComparison.Ordinal) >= 0 ||
                    cur.IndexOf("快速传送", StringComparison.Ordinal) >= 0 ||
                    cur.IndexOf("Quick", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    cur.IndexOf("Fast Travel", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    t.text = want;
                }
            }
        }
    }
}
