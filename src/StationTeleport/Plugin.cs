using System;
using BepInEx;
using BepInEx.Logging;
using CommonAPI;
using CommonAPI.Systems;
using HarmonyLib;
using UnityEngine;
using xiaoye97;

namespace StationTeleport
{
    [BepInPlugin(C.Guid, C.Name, C.Version)]
    [BepInDependency(CommonAPIPlugin.GUID)]
    [BepInDependency(LDBToolPlugin.MODGUID)]
    [CommonAPISubmoduleDependency(nameof(ProtoRegistry))]
    public class Plugin : BaseUnityPlugin
    {
        public static ManualLogSource Log;
        public static Plugin Instance;

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            Log.LogInfo(C.Name + " v" + C.Version + " 启动中…");

            try
            {
                _harmony = new Harmony(C.Guid);
                _harmony.PatchAll(typeof(Plugin).Assembly);
                Log.LogInfo("已注入物流列表条目 / 机甲动作 / 星图传送补丁");
            }
            catch (Exception ex)
            {
                Log.LogError("Harmony 补丁失败: " + ex);
            }

            // 曲率聚焦透镜：物品 + 配方 + 科技节点（交给 LDBTool 的 PreAdd / PostAdd 队列，与 EnergyHub 同一套路）
            try
            {
                Protos.Register();
            }
            catch (Exception ex)
            {
                Log.LogError("注册曲率聚焦透镜 proto 失败: " + ex);
            }
        }

        private void Update()
        {
            // 传送空间通道：通道生成阶段机甲播放激光动作、向通道发射能量光束，同时原地预加载目标星球/星系的数据与影像（地形模型），
            // 全部完成后再一次性切换星球、落站并对齐镜头，通道消散。全程由机甲面前的空间通道特效呈现。
            StationTeleport.Tick();

            // 兜底：正常情况下 LDBTool 的 PostAddDataAction 已回调 PreloadAll（Pre 批次已进表）；
            // 只有 LDBTool 的 Post 阶段确实走完（回调已触发 / 已被置空）却仍未预加载时才重试，
            // 不要抢在 LDBTool Pre Loading 之前执行（否则 proto 会被重复 Add、科技解锁配方被重复追加）。
            if (!Protos.Preloaded && GameMain.data != null &&
                (Protos.PostAddFired || LDBTool.PostAddDataAction == null) &&
                Time.frameCount % 30 == 0)
            {
                try { Protos.PreloadAll(); }
                catch (Exception ex) { Log.LogWarning("proto 延迟预加载失败: " + ex.Message); }
            }
            if (Protos.Preloaded && Time.frameCount % 30 == 0)
            {
                try { Protos.EnsureTechState(); }
                catch (Exception ex) { Log.LogWarning("科技状态兜底失败: " + ex.Message); }
            }
        }

        private void OnDestroy()
        {
            try
            {
                if (_harmony != null)
                    _harmony.UnpatchSelf();
            }
            catch
            {
            }
        }
    }
}
