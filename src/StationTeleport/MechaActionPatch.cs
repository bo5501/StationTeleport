using HarmonyLib;
using UnityEngine;

namespace StationTeleport
{
    /// <summary>
    /// 传送空间通道生成期间，让机甲播放原版「采矿激光」动作（PlayerAnimator 的 mining-0 动画层）。
    ///
    /// 反编译得到的两处可复用机制：
    ///   1. PlayerAnimator.CalculateSkillWeights 用 controller.actionMine.miningId > 0 驱动 miningWeight，
    ///      AnimateMiningState 再把 mining_weight 赋给 mining-0 动画层；
    ///   2. PlayerEffect.LateUpdate 在 animator.miningWeight > 0.99 时自动播放手部的 torchEffect 粒子
    ///      （机甲采矿时的激光/焊接火花）。
    ///
    /// 这里只在 PlayerAnimator.CalculateSkillWeights 后置补丁里把 miningWeight 拉向 1，
    /// 不改 PlayerAction_Mine.miningId，所以不会真的采集资源、消耗能量或破坏矿物，只是播放动作与粒子。
    /// </summary>
    [HarmonyPatch(typeof(PlayerAnimator), "CalculateSkillWeights")]
    internal static class MechaActionPatch
    {
        private static void Postfix(PlayerAnimator __instance)
        {
            if (__instance == null || __instance.player == null || __instance.player != GameMain.mainPlayer)
                return;
            if (!StationTeleport.IsLaserChanneling)
                return;

            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.05f);
            __instance.miningWeight = Mathf.MoveTowards(__instance.miningWeight, 1f, dt / 0.12f);
        }
    }
}
