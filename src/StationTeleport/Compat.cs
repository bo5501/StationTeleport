using System;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using UnityEngine;

namespace StationTeleport
{
    /// <summary>
    /// 与「创世之书」（ProjectGenesis）和「星环」（ProjectOrbitalRing）的星图快速移动兼容。
    ///
    /// 这两个 MOD（二选一使用，不会同时加载）都会用 transpiler 改写原版
    /// UIStarmap.UpdateCursorView / UIStarmap.OnFastTravelButtonClick：
    /// 让原版沙盒模式下的「快速移动」在非沙盒存档里解锁各自科技后也能用，并且在点击时按各自的规则消耗：
    ///   · 创世之书（GUID: org.LoShin.GenesisBook，程序集 ProjectGenesis，
    ///     类型 ProjectGenesis.Patches.FastTravelPatches）：
    ///       科技「量子折跃」+ 12,000,000,000 能量 + 负熵奇点 ×1，给 1800 tick 无敌；
    ///   · 星环（GUID: org.ProfessorCat305.OrbitalRing，程序集 ProjectOrbitalRing，
    ///     类型 ProjectOrbitalRing.Patches.Logic.FastTravelPatches）：
    ///       科技「坐标引擎 (1934)」+ 机甲核心能量（QueryEnergy 12G 内的可用量），给 1800 tick 无敌。
    ///
    /// 它们和本 MOD 的星图「空间传送」共用原版 fastTravelButton（显隐由 UpdateCursorView 控制、
    /// 点击走 OnFastTravelButtonClick，并被本 MOD 的 Prefix 拦截），所以按「检测 → 分流」兼容：
    ///   · 按钮显隐：调用对应 MOD 的 IsFastTravelTechUnlocked(sandboxToolsEnabled) 作为门槛
    ///     （未解锁对应科技时不显示按钮，和它们的原版行为一致）；
    ///   · 点击消耗：调用对应 MOD 的 IsFastTravelEnabled(sandboxToolsEnabled)，由它完成校验、
    ///     弹提示（未解锁 / 能量不足 / 物品不足）与扣除；成功后本 MOD 不再扣曲率聚焦透镜，
    ///     直接走空间通道传送流程；返回 false 则取消本次传送（对方已弹提示）；
    ///   · 两者都未加载：本 MOD 走自己的曲率聚焦透镜消耗。
    ///
    /// 全部通过反射调用，本 MOD 不引用它们的程序集；找不到类型 / 方法或调用异常时自动回退为默认行为，不影响启动。
    /// </summary>
    internal static class Compat
    {
        public const string GenesisGuid = "org.LoShin.GenesisBook";
        public const string OrbitalRingGuid = "org.ProfessorCat305.OrbitalRing";

        private const string GenesisAsm = "ProjectGenesis";
        private const string GenesisType = "ProjectGenesis.Patches.FastTravelPatches";
        private const string OrbitalRingAsm = "ProjectOrbitalRing";
        private const string OrbitalRingType = "ProjectOrbitalRing.Patches.Logic.FastTravelPatches";

        internal enum CompatTravelMod
        {
            None,
            GenesisBook,
            OrbitalRing,
        }

        private static bool _detected;
        private static CompatTravelMod _mod = CompatTravelMod.None;
        private static string _modLabel = "";
        private static MethodInfo _isFastTravelTechUnlocked;
        private static MethodInfo _isFastTravelEnabled;
        private static int _warnCount;

        /// <summary>是否加载了需要兼容星图快速移动的 MOD（创世之书 或 星环）。</summary>
        public static bool HasCompatMod
        {
            get { Detect(); return _mod != CompatTravelMod.None; }
        }

        /// <summary>兼容 MOD 的显示名（创世之书 / 星环；无则空串），仅用于日志。</summary>
        public static string CompatModName
        {
            get { Detect(); return _modLabel; }
        }

        /// <summary>
        /// 星图「空间传送」按钮是否显示：兼容 MOD 环境下跟随对应 MOD 的科技门槛
        /// （创世之书=量子折跃；星环=坐标引擎 1934）；未加载兼容 MOD 时恒为 true。
        /// </summary>
        public static bool StarmapButtonVisible()
        {
            if (!HasCompatMod)
                return true;
            try
            {
                return (bool)_isFastTravelTechUnlocked.Invoke(null, new object[] { GameMain.sandboxToolsEnabled });
            }
            catch (Exception ex)
            {
                Warn("调用 " + _modLabel + " 星图快速移动科技检查失败（按可用来处理）: " + ex.Message);
                return true;
            }
        }

        /// <summary>
        /// 兼容 MOD 环境下点击星图「空间传送」时调用对应 MOD 的快速移动消耗代码。
        /// 返回 true：沙盒免费或对方已完成校验与扣除（能量 / 负熵奇点等，与它们的快速移动一致）；
        /// 返回 false：不满足条件（对方已自行弹提示：未解锁科技 / 能量不足 / 物品不足），调用方应取消传送。
        /// 未加载兼容 MOD 时直接返回 true（调用方会走曲率聚焦透镜逻辑）。
        /// </summary>
        public static bool TryPayCompatTravel()
        {
            if (!HasCompatMod)
                return true;
            try
            {
                bool ok = (bool)_isFastTravelEnabled.Invoke(null, new object[] { GameMain.sandboxToolsEnabled });
                if (Plugin.Log != null)
                    Plugin.Log.LogInfo("星图传送消耗（" + _modLabel + " 快速移动逻辑）: " + (ok ? "已扣除" : "条件不满足，已取消"));
                return ok;
            }
            catch (Exception ex)
            {
                Warn("调用 " + _modLabel + " 星图快速移动消耗失败（已取消本次传送）: " + ex.Message);
                return false;
            }
        }

        // ---------------- 检测 / 反射绑定 ----------------

        private static void Detect()
        {
            if (_detected)
                return;
            try
            {
                bool pending = false;
                if (TryBind(GenesisGuid, GenesisAsm, GenesisType, out pending))
                {
                    _mod = CompatTravelMod.GenesisBook;
                    _modLabel = "创世之书";
                    _detected = true;
                    Log("检测到创世之书（ProjectGenesis）已加载：星图快速移动改走其科技门槛与消耗（量子折跃 + 能量 + 负熵奇点）");
                    return;
                }
                if (pending)
                    return;

                if (TryBind(OrbitalRingGuid, OrbitalRingAsm, OrbitalRingType, out pending))
                {
                    _mod = CompatTravelMod.OrbitalRing;
                    _modLabel = "星环";
                    _detected = true;
                    Log("检测到星环（ProjectOrbitalRing）已加载：星图快速移动改走其科技门槛与消耗（坐标引擎 + 机甲核心能量）");
                    return;
                }
                if (pending)
                    return;

                // 两个兼容 MOD 都没有安装：等进入游戏后再定死，避免启动早期误判。
                if (GameMain.data != null)
                {
                    _detected = true;
                    _mod = CompatTravelMod.None;
                    _modLabel = "";
                }
            }
            catch (Exception ex)
            {
                Warn("兼容检测异常: " + ex.Message);
                _detected = true;
            }
        }

        private static bool TryBind(string guid, string asmName, string typeName, out bool pending)
        {
            pending = false;
            try
            {
                PluginInfo info;
                if (!Chainloader.PluginInfos.TryGetValue(guid, out info) || info == null)
                    return false;

                Assembly asm = info.Instance != null ? info.Instance.GetType().Assembly : FindLoadedAssembly(asmName);
                if (asm == null)
                {
                    pending = true;   // 已登记但插件还没 Awake，下一次再试
                    return false;
                }

                Type t = asm.GetType(typeName, false);
                if (t == null)
                    return false;

                MethodInfo tech = t.GetMethod("IsFastTravelTechUnlocked", BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(bool) }, null);
                MethodInfo pay = t.GetMethod("IsFastTravelEnabled", BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(bool) }, null);
                if (tech == null || pay == null)
                {
                    Warn("兼容：找到 " + typeName + " 但缺少 IsFastTravelTechUnlocked / IsFastTravelEnabled（MOD 版本不匹配？），回退为默认透镜消耗");
                    return false;
                }

                _isFastTravelTechUnlocked = tech;
                _isFastTravelEnabled = pay;
                return true;
            }
            catch (Exception ex)
            {
                Warn("兼容：绑定 " + typeName + " 失败: " + ex.Message);
                return false;
            }
        }

        private static Assembly FindLoadedAssembly(string name)
        {
            try
            {
                Assembly[] list = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < list.Length; i++)
                {
                    if (string.Equals(list[i].GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                        return list[i];
                }
            }
            catch
            {
            }
            return null;
        }

        private static void Log(string msg)
        {
            if (Plugin.Log != null)
                Plugin.Log.LogInfo("兼容：" + msg);
        }

        private static void Warn(string msg)
        {
            if (Plugin.Log != null && _warnCount < 5)
            {
                _warnCount++;
                Plugin.Log.LogWarning(msg);
            }
        }
    }
}
