using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace StationTeleport
{
    /// <summary>
    /// 传送核心逻辑。
    ///
    /// 流程为「机甲面前生成空间通道」：点击后机甲前方出现旋涡通道，原地等待目标星球的数据与影像
    /// （地形模型、星系其它行星模型、物流站工厂数据与渲染）全部加载完成，通道完全开启后才执行传送，
    /// 并在同一帧把镜头对齐到目的地，避免跨星系时镜头先跳到目标星系 / 停留在航行视角。
    ///
    /// 路径：
    ///  ① 目标站在当前星球：直接本地瞬时传送（和游戏内星球传送同一套坐标换算）。
    ///  ② 目标站在同一恒星系的其它星球：通道生成阶段预加载该星球的地形模型（planet.Load）；
    ///     完成后切本地星球、刷新星球模拟器与镜头，落到站边。
    ///  ③ 目标站在其它恒星系：通道生成阶段用 PlanetModelingManager.RequestLoadStar 在后台加载目标星系
    ///     全部行星的地形模型（通过 Harmony 补丁把尚未成为本地星系的星球 GameObject 隐藏，不会渲染到当前场景）；
    ///     等星系影像加载完成后，才一次性切星系、切星球、注册并激活目标星系
    ///     的 PlanetSimulator、把玩家放到站边，并立即重置镜头。
    ///     全程不调用原版快速航行，所以玩家/镜头在加载完成前不会提前切走。
    ///
    /// 注意：非本地星球的工厂（LoadFactory）不能提前加载 —— GameMain.gpuiManager 是全局唯一、绑定本地星球的
    /// 实例化渲染管理器，提前加载会把目标星球的 objId 索引到当前星球的 vegePool / entityPool 上直接越界崩溃，
    /// 且 FactoryModel.Init 会 Reset 清空当前星球的渲染。工厂数据在存档导入时已存在于 planet.factory 中，
    /// 工厂的显示与碰撞在切换为本地星球后由原版 ArrivePlanet → OnActivePlanetLoaded → LoadFactory 正常加载。
    ///
    /// 所有坐标都用星球本地坐标 <c>Player.position / entityData.pos</c>，
    /// 世界坐标 <c>uPosition = planet.uPosition + planet.runtimeRotation * position</c>。
    /// </summary>
    internal static class StationTeleport
    {
        private enum Phase
        {
            Idle,
            /// <summary>星图点击后：先关闭星图界面、等镜头/视角返回机甲，再开始生成空间通道。</summary>
            WaitView,
            /// <summary>原地生成通道，同时加载目标星球/星系数据与影像，完成后执行传送。</summary>
            Preload,
            /// <summary>通道已开启，短暂闪光后立刻切星球并落站。</summary>
            Complete,
        }

        private static Phase _phase = Phase.Idle;

        /// <summary>本次传送是否需要扣除 1 个曲率聚焦透镜（兼容创世之书 / 星环时可被它们的快速移动消耗替代）。</summary>
        private static bool _consumeLens = true;

        /// <summary>是否正在通过空间通道蓄能（供 MechaActionPatch 驱动机甲激光动作）。</summary>
        internal static bool IsLaserChanneling => _phase == Phase.Preload || _phase == Phase.Complete;

        /// <summary>是否正在传送流程中（星图传送按钮置灰用）。</summary>
        internal static bool IsPortalBusy => _phase != Phase.Idle;
        private static int _astroId;
        private static int _objId;
        private static float _startRealtime;
        private static float _completeAt;
        private static bool _cancellable;

        /// <summary>被我们预加载并隐藏了模型的非本地星系（星球 GameObject 由补丁隐藏）。</summary>
        private static readonly HashSet<int> HiddenStarIds = new HashSet<int>();

        /// <summary>放弃的跨星系预加载：等建模/工厂加载结束后把已加载星球卸掉，恢复原版可访问状态。</summary>
        private static StarData _abandonStar;

        // 读 PlanetModelingManager 的私有加载阶段，用来让进度条更平滑（取不到就用公开字段兜底）
        private static readonly FieldInfo ModelingPlanetField =
            typeof(PlanetModelingManager).GetField("currentModelingPlanet", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo ModelingStageField =
            typeof(PlanetModelingManager).GetField("currentModelingStage", BindingFlags.Static | BindingFlags.NonPublic);

        public static void OnTeleportClicked(UIControlPanelStationEntry entry)
        {
            try
            {
                if (entry == null || !entry.isTargetDataValid)
                    return;

                ControlPanelTarget t = entry.target;
                PlanetData planet = GameMain.galaxy.PlanetById(t.astroId);
                if (planet == null)
                {
                    Tip("找不到目标星球");
                    return;
                }

                if (!CanStartTeleport())
                    return;
                if (!RequireLens())
                    return;
                _consumeLens = true;   // 物流站列表 / 同星球瞬时传送：始终消耗曲率聚焦透镜

                // ① 当前星球：直接瞬时传送（同样消耗 1 个曲率聚焦透镜）
                if (planet == GameMain.localPlanet)
                {
                    if (TeleportOnPlanet(planet, t.objId))
                    {
                        TakeLens();
                        Tip("已传送至 " + planet.displayName + " 的物流站");
                    }
                    else
                    {
                        Tip("传送失败：目标物流站不存在");
                    }
                    return;
                }

                StartPortal(planet, t.objId);
            }
            catch (Exception ex)
            {
                FailWarp("传送失败", null);
                Plugin.Log.LogWarning("传送失败: " + ex);
            }
        }

        /// <summary>
        /// 星图里点击星球后的「空间传送」按钮（复用原版沙盒快速移动按钮的位置与样式）：
        /// 与物流站传送同一套通道流程；目标星球有物流站就落到物流站旁，没有物流站就落到星球表面。
        /// </summary>
        public static void OnPlanetTeleportClicked(PlanetData planet)
        {
            try
            {
                if (planet == null)
                    return;
                if (!CanStartTeleport())
                    return;
                if (planet == GameMain.localPlanet)
                {
                    Tip("已在当前星球");
                    return;
                }

                bool compatPaid = false;
                if (Compat.HasCompatMod)
                {
                    // 兼容创世之书 / 星环：这两者都改写了原版星图「快速移动」（同一个 fastTravelButton），
                    // 各自有自己的科技门槛和消耗（创世之书：量子折跃 + 能量 + 负熵奇点；星环：坐标引擎 + 能量）。
                    // 这里调用对应 MOD 的 IsFastTravelEnabled(sandboxToolsEnabled) 完成校验、弹提示与扣除；
                    // 不满足条件时对方已经弹出提示，本 MOD 直接放弃；成功后不再扣曲率聚焦透镜。
                    if (!Compat.TryPayCompatTravel())
                        return;
                    compatPaid = true;
                }
                else if (!RequireLens())
                {
                    return;
                }

                int objId = FindStationEntityId(planet);
                if (Plugin.Log != null)
                    Plugin.Log.LogInfo("星图传送目标: " + planet.star.displayName + " · " + planet.displayName +
                                       (objId > 0 ? " 物流站 entityId=" + objId : " 无物流站，落星球表面") +
                                       (compatPaid ? "（消耗由 " + Compat.CompatModName + " 快速移动逻辑扣除）" : "（消耗 1 个曲率聚焦透镜）"));
                _consumeLens = !compatPaid;

                // 新流程：先关闭星图界面回到机甲视角，等视角真正切回后再开始生成空间通道（Tick → WaitView）。
                _astroId = planet.id;
                _objId = objId;
                _startRealtime = Time.realtimeSinceStartup;
                _completeAt = 0f;
                _cancellable = false;
                _phase = Phase.WaitView;
                CloseStarmapAndReturnToMecha();
            }
            catch (Exception ex)
            {
                FailWarp("传送失败", planet);
                Plugin.Log.LogWarning("星图星球传送失败: " + ex);
            }
        }

        /// <summary>星图点击「空间传送」后：立即关闭星图界面，让镜头/视角回到机甲。</summary>
        private static void CloseStarmapAndReturnToMecha()
        {
            try
            {
                UIRoot root = UIRoot.instance;
                UIGame uiGame = root != null ? root.uiGame : null;
                if (uiGame != null && uiGame.starmap != null && uiGame.starmap.active)
                    uiGame.ShutStarmapImmediately();   // starmap._Close()：立即关闭，不等淡出动画
                if (Plugin.Log != null)
                    Plugin.Log.LogInfo("星图传送：已关闭星图界面，等待视角返回机甲…");
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning("关闭星图界面失败: " + ex.Message);
            }
        }

        /// <summary>
        /// WaitView 阶段：等星图界面关闭、视角模式从星图切回机甲（UIGame.Update 的 DetermineViewMode），
        /// 再多留一点点时间（约 3~4 帧）让镜头完成切换，然后才真正开始生成空间通道特效与预加载。
        /// </summary>
        private static void TickWaitView(PlanetData planet, float now)
        {
            UIGame uiGame = UIRoot.instance != null ? UIRoot.instance.uiGame : null;
            bool starmapOpen = uiGame != null && uiGame.starmap != null && uiGame.starmap.active;
            bool starmapMode = UIGame.viewMode == EViewMode.Starmap;
            float waited = now - _startRealtime;
            bool timeout = waited > 2.5f;

            if (!timeout && (starmapOpen || starmapMode || waited < C.ViewReturnHold))
                return;

            if (Plugin.Log != null)
                Plugin.Log.LogInfo("已返回机甲视角（等待 " + waited.ToString("0.000") + "s" +
                                   (timeout ? "，超时强制继续" : "") + "），开始生成空间通道");
            StartPortal(planet, _objId);
        }

        private static bool CanStartTeleport()
        {
            Player p = GameMain.mainPlayer;
            if (p == null)
                return false;
            if (!p.isAlive)
            {
                Tip("机甲已损毁，无法传送");
                return false;
            }
            if (_phase != Phase.Idle || p.fastTravelling || p.warping)
            {
                Tip("正在传送中…");
                return false;
            }
            return true;
        }

        /// <summary>每次传送消耗 1 个曲率聚焦透镜：开始前校验，执行传送 / 完成时真正扣除。</summary>
        private static bool RequireLens()
        {
            Player p = GameMain.mainPlayer;
            if (p != null && p.package != null && p.package.GetItemCount(C.LensItemId) > 0)
                return true;
            Tip("缺少曲率聚焦透镜（每次传送消耗 1 个）");
            return false;
        }

        private static bool TakeLens()
        {
            try
            {
                Player p = GameMain.mainPlayer;
                if (p == null || p.package == null)
                    return false;
                int inc;
                int taken = p.package.TakeItem(C.LensItemId, 1, out inc);
                if (taken > 0)
                {
                    if (Plugin.Log != null)
                        Plugin.Log.LogInfo("传送消耗曲率聚焦透镜 ×1（剩余 " + p.package.GetItemCount(C.LensItemId) + "）");
                    return true;
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning("扣除曲率聚焦透镜失败: " + ex.Message);
            }
            return false;
        }

        /// <summary>进入通道预加载阶段（同星系加载目标星球模型；跨星系后台加载整个星系并隐藏渲染）。</summary>
        private static void StartPortal(PlanetData planet, int objId)
        {
            StarData star = planet.star;
            bool sameStar = star == GameMain.localStar;

            // 若之前放弃过同一星系的预加载，取消清理（正好复用这些已加载数据）
            if (_abandonStar == star)
                _abandonStar = null;

            _astroId = planet.id;
            _objId = objId;
            _startRealtime = Time.realtimeSinceStartup;
            _completeAt = 0f;
            _cancellable = true;
            _phase = Phase.Preload;

            // 跨星系：标记该星系为隐藏预加载，并请求加载该星系全部行星的地形模型（后台线程）
            if (!sameStar)
            {
                HiddenStarIds.Add(star.id);
                if (Plugin.Log != null)
                    Plugin.Log.LogInfo("开始跨星系预加载: " + star.displayName + " 行星数=" + star.planetCount);
                try
                {
                    PlanetModelingManager.RequestLoadStar(star);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("请求加载目标星系失败: " + ex.Message);
                }
            }
            else if (!planet.loaded && !planet.loading)
            {
                // 同星系：仅加载目标星球模型（不能调用 star.Load，否则会重置当前星系星球模拟器数组）
                try
                {
                    planet.Load();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("请求加载目标星球失败: " + ex.Message);
                }
            }

            PortalVfx.Show(star.displayName + " · " + planet.displayName, false);
        }

        /// <summary>找一个目标星球上的物流站实体（任意类型）；没有就返回 0，改落星球表面。</summary>
        private static int FindStationEntityId(PlanetData planet)
        {
            try
            {
                PlanetFactory factory = planet != null ? planet.factory : null;
                if (factory == null || factory.entityPool == null)
                    return 0;
                for (int i = 1; i < factory.entityPool.Length; i++)
                {
                    EntityData ed = factory.entityPool[i];
                    if (ed.stationId > 0 && ed.pos.sqrMagnitude > 0.01f)
                        return i;
                }
            }
            catch
            {
            }
            return 0;
        }

        /// <summary>被 Harmony 补丁在 PlanetSimulator 创建时调用：隐藏预加载星系的星球模型。</summary>
        internal static void OnPlanetSimulatorCreated(PlanetSimulator sim, PlanetData planet)
        {
            try
            {
                if (sim == null || planet == null || sim.gameObject == null)
                    return;
                if (!HiddenStarIds.Contains(planet.star.id))
                    return;
                if (GameMain.localStar == planet.star)
                    return;
                if (sim.gameObject.activeSelf)
                    sim.gameObject.SetActive(false);
            }
            catch
            {
            }
        }

        /// <summary>每帧推进通道特效与传送状态机。</summary>
        public static void Tick()
        {
            // 通道特效每帧刷新位置 / 动画（消散阶段也要继续跑）
            PortalVfx.UpdateVisual();

            // 放弃的跨星系预加载清理（不阻塞主状态机）
            TickAbandon();

            if (_phase == Phase.Idle)
                return;

            try
            {
                float now = Time.realtimeSinceStartup;
                float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);

                if (now - _startRealtime > C.TravelTimeout)
                {
                    PlanetData cur = GameMain.galaxy != null ? GameMain.galaxy.PlanetById(_astroId) : null;
                    FailWarp("传送失败：加载超时", cur);
                    return;
                }

                Player p = GameMain.mainPlayer;
                if (p == null || !p.isAlive || GameMain.data == null || GameMain.galaxy == null)
                {
                    PlanetData cur = GameMain.galaxy != null ? GameMain.galaxy.PlanetById(_astroId) : null;
                    CancelQuietly();
                    if (cur != null && cur.star != GameMain.localStar && HiddenStarIds.Contains(cur.star.id))
                        AbandonStar(cur.star);
                    return;
                }

                PlanetData planet = GameMain.galaxy.PlanetById(_astroId);
                if (planet == null)
                {
                    FailWarp("传送失败：目标星球不存在", null);
                    return;
                }

                // 预加载阶段可按 ESC 取消（跨星系会后台清理已加载的隐藏星球）
                if (_cancellable && _phase == Phase.Preload && Input.GetKeyDown(KeyCode.Escape))
                {
                    bool cross = planet.star != GameMain.localStar;
                    CancelQuietly();
                    if (cross)
                        AbandonStar(planet.star);
                    Tip("已取消传送");
                    return;
                }

                switch (_phase)
                {
                    case Phase.WaitView:
                        TickWaitView(planet, now);
                        break;
                    case Phase.Preload:
                        TickPreload(planet, now, dt);
                        break;
                    case Phase.Complete:
                        TickComplete(planet, now);
                        break;
                }
            }
            catch (Exception ex)
            {
                PlanetData cur = GameMain.galaxy != null ? GameMain.galaxy.PlanetById(_astroId) : null;
                FailWarp("传送失败", cur);
                Plugin.Log.LogWarning("传送轮询异常: " + ex);
            }
        }

        // ───────────────────────── 原地加载：模型 + 影像 + 工厂 ─────────────────────────

        private static void TickPreload(PlanetData planet, float now, float dt)
        {
            StarData star = planet.star;
            bool crossStar = star != GameMain.localStar;

            // 跨星系：确保预加载星系的星球对象始终处于隐藏状态（补丁兜底 + 轮询兜底）
            if (crossStar)
            {
                HiddenStarIds.Add(star.id);
                HideLoadedStarPlanets(star);
            }

            // 模型 / 地形影像加载（后台线程）
            if (!planet.loaded && !planet.loading)
            {
                if (crossStar)
                {
                    if (!star.loaded)
                        PlanetModelingManager.RequestLoadStar(star);
                }
                else
                {
                    planet.Load();
                }
            }

            // 就绪条件：只等目标星球（跨星系时等目标星系全部行星）的地形模型 / 影像加载完成。
            //
            // 这里绝对不能对非本地星球调用 planet.LoadFactory()：
            //   GameMain.gpuiManager 是全局唯一、绑定本地星球的实例化渲染管理器
            //   （activeFactory = 本地星球的工厂，FactoryModel.Init 还会 Reset 掉它）。
            //   预加载非本地星球的工厂时，LoadingPlanetFactoryMain 会调用 gpuiManager.AddModel，
            //   VegeRenderer.AddInst 用目标星球的植物 objId 去索引本地星球的 vegePool → IndexOutOfRange 崩溃，
            //   同时 Reset 还会清掉当前星球的全部建筑/植被模型。
            // 工厂数据（entityPool 等）在存档导入时就已在 planet.factory 里；工厂的显示 / 碰撞在切换为本地星球后，
            // 由原版 ArrivePlanet → OnActivePlanetLoaded → LoadFactory 按正常流程加载。
            bool modelsReady = planet.loaded && (!crossStar || star.loaded);
            // 即使数据已经就绪，也保留一个短暂的蓄能时间，让机甲激光动作和通道成形完整播出来
            if (modelsReady && now - _startRealtime >= C.PortalMinTime)
            {
                BeginComplete(now);
                return;
            }

            float modelP = crossStar ? StarModelProgress(star) : ModelingProgress(planet);
            float progress = 0.05f + 0.90f * modelP;
            UpdateCharging(modelsReady ? "机甲激光注入能量中…" : "正在加载星球数据与影像…", progress, now, dt);
        }

        private static void BeginComplete(float now)
        {
            _phase = Phase.Complete;
            _completeAt = now;
            PortalVfx.Complete();
        }

        private static void TickComplete(PlanetData planet, float now)
        {
            if (now - _completeAt < C.CompleteHold)
                return;

            _phase = Phase.Idle;

            // 先算落脚点（失败就不切星系），再一次性完成：切星系 → 切星球 → 注册/激活模拟器 → 落站 → 对齐镜头
            if (ExecuteWarp(planet, _objId))
            {
                Tip("已传送至 " + planet.star.displayName + " · " + planet.displayName +
                    (_objId > 0 ? " 的物流站" : ""));
                if (Plugin.Log != null)
                {
                    Player pl = GameMain.mainPlayer;
                    Plugin.Log.LogInfo("传送完成: " + planet.star.displayName + " · " + planet.displayName +
                                       " objId=" + _objId +
                                       " localPos=" + (pl != null ? pl.transform.localPosition.ToString() : "-") +
                                       " localStar=" + (GameMain.localStar != null ? GameMain.localStar.displayName : "-") +
                                       " factoryLoading=" + planet.factoryLoading +
                                       " factoryLoaded=" + planet.factoryLoaded);
                }
            }
            else
            {
                Tip("传送失败：目标物流站不存在");
            }

            // 传送完成，通道在原地迅速消散
            PortalVfx.FadeOut(C.PortalFadeOut);
            _consumeLens = true;
        }

        private static void UpdateCharging(string status, float targetProgress, float now, float dt)
        {
            PortalVfx.SetStatus(status);
            PortalVfx.SetHint(_cancellable ? "按 ESC 取消传送" : "");
            PortalVfx.SetProgress(Mathf.Clamp(targetProgress, 0f, 0.97f), dt);
        }

        private static void FailWarp(string message, PlanetData planet)
        {
            _phase = Phase.Idle;
            PortalVfx.Hide();
            Tip(message);

            if (planet != null && planet.star != null && HiddenStarIds.Contains(planet.star.id) &&
                planet.star != GameMain.localStar)
            {
                AbandonStar(planet.star);
            }
        }

        private static void CancelQuietly()
        {
            _phase = Phase.Idle;
            PortalVfx.Hide();
        }

        // ───────────────────────── 跨星系预加载的隐藏 / 放弃清理 ─────────────────────────

        private static void HideLoadedStarPlanets(StarData star)
        {
            if (star == null || GameMain.localStar == star)
                return;

            for (int i = 0; i < star.planetCount; i++)
            {
                PlanetData pd = star.planets[i];
                if (pd == null || !pd.loaded || pd.gameObject == null)
                    continue;
                if (pd.gameObject.activeSelf)
                    pd.gameObject.SetActive(false);
            }
        }

        private static void AbandonStar(StarData star)
        {
            if (star == null)
                return;
            if (!HiddenStarIds.Contains(star.id))
                return;
            _abandonStar = star;
        }

        /// <summary>
        /// 放弃跨星系预加载后的延迟清理：PlanetData.Unload 在星球仍处于 loading 时会直接返回，
        /// 所以等该星系所有星球建模结束、工厂加载结束后再逐个卸载，使原版星图快速旅行仍可正常加载该星系。
        /// </summary>
        private static void TickAbandon()
        {
            StarData star = _abandonStar;
            if (star == null)
                return;

            try
            {
                if (GameMain.localStar == star)
                {
                    _abandonStar = null;
                    return;
                }

                for (int i = 0; i < star.planetCount; i++)
                {
                    PlanetData p = star.planets[i];
                    if (p == null)
                        continue;
                    if (p.loading || p.factoryLoading)
                        return;
                }

                HiddenStarIds.Remove(star.id);
                _abandonStar = null;

                for (int i = 0; i < star.planetCount; i++)
                {
                    PlanetData p = star.planets[i];
                    if (p == null)
                        continue;
                    if (p.loaded || p.factoryLoaded)
                        p.Unload();
                }

                if (Plugin.Log != null)
                    Plugin.Log.LogInfo("已清理放弃的预加载星系: " + star.displayName);
            }
            catch (Exception ex)
            {
                _abandonStar = null;
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning("清理预加载星系异常: " + ex.Message);
            }
        }

        // ───────────────────────── 执行传送 + 镜头对齐 ─────────────────────────

        /// <summary>
        /// 数据/影像全部就绪后的一次性传送：
        ///   · 跨星系：ArriveStar 卸载旧星系，重建 planetSimulators 数组，手动注册并激活目标星系已加载的行星模拟器
        ///     （预加载阶段它们不是在本地星系创建的，原版不会自动注册）；
        ///   · 同星系：沿用已注册的 PlanetSimulator；
        ///   · ArrivePlanet 切本地星球 → 玩家落到站边 → 刷新星球模拟器 → 镜头重置并立即到位。
        /// </summary>
        private static bool ExecuteWarp(PlanetData planet, int entityId)
        {
            Vector3 target;
            EMovementState state;
            if (!ResolveLanding(planet, entityId, out target, out state))
                return false;

            // 每次传送消耗 1 个曲率聚焦透镜（点击时已校验过数量；这里在确认能够落地后才真正扣除）。
            // 若本次消耗已由兼容 MOD（创世之书 / 星环）的星图快速移动逻辑扣除，则不再重复扣透镜。
            if (_consumeLens)
                TakeLens();

            GameData data = GameMain.data;
            StarData star = planet.star;
            bool crossStar = data.localStar != star;

            if (crossStar)
            {
                HiddenStarIds.Remove(star.id);
                // LeavePlanet + LeaveStar（卸载出发星系所有星球与模拟器），并切 localStar；
                // 目标星系已全部加载完成，ArriveStar 不会再次请求加载。
                data.ArriveStar(star);
            }

            UniverseSimulator us = GameMain.universeSimulator;
            if (us != null && (us.planetSimulators == null || us.planetSimulators.Length != star.planetCount))
                us.SetLocalStar(star);

            if (us != null && us.planetSimulators != null)
            {
                for (int i = 0; i < star.planetCount; i++)
                {
                    PlanetData pd = star.planets[i];
                    if (pd == null || !pd.loaded || pd.gameObject == null)
                        continue;

                    PlanetSimulator sim = pd.gameObject.GetComponent<PlanetSimulator>();
                    if (sim == null)
                        continue;

                    if (pd.index >= 0 && pd.index < us.planetSimulators.Length &&
                        us.planetSimulators[pd.index] == null)
                    {
                        us.planetSimulators[pd.index] = sim;
                    }

                    if (!pd.gameObject.activeSelf)
                        pd.gameObject.SetActive(true);
                    if (pd.bodyObject != null && !pd.bodyObject.activeSelf)
                        pd.bodyObject.SetActive(true);
                }
            }

            // ArrivePlanet 把 localPlanet 切到目标星球，并在 OnActivePlanetLoaded 里请求 target.LoadFactory()。
            // 此时 gpuiManager.activeFactory 已经是目标星球的工厂，工厂的显示 / 碰撞走原版正常流程随后加载。
            if (data.localPlanet != planet)
                data.ArrivePlanet(planet);

            ApplyTeleport(planet, target, state);

            // 立刻把目标星系的所有 PlanetSimulator 归位（本地星球 transform 清零、isLocal、碰撞层），
            // 不等下一帧 UniverseSimulator.GameTick，避免第一帧画面/镜头用到旧星球 transform。
            RefreshSimulators(star);

            // 镜头直接切到新位置并复位到默认视角，避免镜头从旧星系/航行视角飞过来或朝向错乱。
            AlignCamera();

            return true;
        }

        private static void RefreshSimulators(StarData star)
        {
            try
            {
                if (star == null)
                    return;
                if (star != GameMain.localStar)
                    return;

                UniverseSimulator us = GameMain.universeSimulator;
                if (us == null)
                    return;

                Player p = GameMain.mainPlayer;
                VectorLF3 upos = p != null ? p.uPosition : VectorLF3.zero;
                // 相机马上会跟随玩家，用玩家的本地坐标近似新星级下的相机位置，避免首帧远景行星缩放异常
                Vector3 camPos = p != null ? p.transform.localPosition : Vector3.zero;

                for (int i = 0; i < star.planetCount; i++)
                {
                    PlanetData pd = star.planets[i];
                    if (pd == null || !pd.loaded || pd.gameObject == null)
                        continue;
                    if (pd.loading || pd.factoryLoading)
                        continue;

                    PlanetSimulator sim = pd.gameObject.GetComponent<PlanetSimulator>();
                    if (sim == null)
                        continue;

                    sim.UpdateUniversalPosition(upos, camPos);
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning("刷新星球模拟器异常: " + ex.Message);
            }
        }

        private static void AlignCamera()
        {
            try
            {
                GameCamera cam = GameCamera.instance;
                if (cam == null)
                    return;

                cam.ResetAll3rdPersonCameraPoses();
                if (cam.sailPoser != null)
                    cam.sailPoser.ResetVars();
                // 接下来几帧跳过模式切换混合，镜头直接按新位置/新朝向计算
                cam.gameBlender.immediateBlendFrames = 3;
                cam.rtsPoser.ToWanted();
                cam.buildPoser.ToWanted();
                cam.planetPoser.ToWanted();
                cam.sailPoser.ToWanted();
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                    Plugin.Log.LogWarning("对齐镜头异常: " + ex.Message);
            }
        }

        // ───────────────────────── 落地坐标与坐标换算 ─────────────────────────

        private static bool ResolveLanding(PlanetData planet, int entityId, out Vector3 target, out EMovementState state)
        {
            target = Vector3.zero;
            state = EMovementState.Walk;

            if (planet == null)
                return false;

            // entityId <= 0：星图点击星球传送且该星球没有物流站 —— 落到星球表面（北极方向，按地形/半径抬高）
            if (entityId <= 0)
            {
                Vector3 dir = Vector3.up;
                if (planet.type == EPlanetType.Gas)
                {
                    // 气态行星没有可站立表面：落在行星外侧保持飞行状态
                    target = dir * (Mathf.Max(planet.realRadius, 1f) + 25f);
                    state = EMovementState.Fly;
                    return true;
                }
                float r;
                if (planet.data != null)
                    r = Mathf.Max(planet.data.QueryModifiedHeight(dir) + 1.5f, planet.realRadius * 0.9f);
                else
                    r = planet.realRadius + 10f;   // 模型/地形数据加载前先落在半径外一点，落地后自然着地
                target = dir * r;
                state = EMovementState.Walk;
                return r > 0.01f;
            }

            PlanetFactory factory = planet.factory;
            if (factory == null || entityId >= factory.entityPool.Length)
                return false;

            EntityData ed = factory.entityPool[entityId];
            if (ed.stationId <= 0)
                return false;

            Vector3 sp = ed.pos;
            if (sp.sqrMagnitude < 0.01f)
                return false;

            if (planet.type == EPlanetType.Gas)
            {
                // 轨道采集器（气态行星）：直接飞在采集器外侧
                float r = Mathf.Max(sp.magnitude, planet.realRadius) + 25f;
                target = sp.normalized * r;
                state = EMovementState.Fly;
            }
            else
            {
                target = FindLandingPos(planet, sp);
                state = EMovementState.Walk;
            }
            return true;
        }

        /// <summary>把玩家放到目标站附近（目标星球必须是当前星球，且工厂已加载）。</summary>
        private static bool TeleportOnPlanet(PlanetData planet, int entityId)
        {
            Vector3 target;
            EMovementState state;
            if (!ResolveLanding(planet, entityId, out target, out state))
                return false;
            ApplyTeleport(planet, target, state);
            return true;
        }

        /// <summary>
        /// 在离站体中心约 <see cref="C.LandDistance"/> 米的星球表面上找一个落脚点：
        /// 绕站体一圈试 12 个方向，取地形最高（优先露出水面 / 海平面以上）的那个方向。
        /// </summary>
        private static Vector3 FindLandingPos(PlanetData planet, Vector3 stationPos)
        {
            Vector3 dir = stationPos.normalized;
            float radius = Mathf.Max(planet.realRadius, 1f);
            float ang = Mathf.Clamp(C.LandDistance / radius, 0.02f, 0.6f);

            Vector3 axisA = Vector3.Cross(dir, Vector3.up);
            if (axisA.sqrMagnitude < 1e-4f)
                axisA = Vector3.Cross(dir, Vector3.right);
            axisA.Normalize();
            Vector3 axisB = Vector3.Cross(dir, axisA).normalized;

            float cosA = Mathf.Cos(ang);
            float sinA = Mathf.Sin(ang);

            Vector3 bestDir = dir;
            float bestH = float.NegativeInfinity;
            bool found = false;

            for (int i = 0; i < 12; i++)
            {
                float a = i * Mathf.PI * 2f / 12f;
                Vector3 tan = (axisA * Mathf.Cos(a) + axisB * Mathf.Sin(a)).normalized;
                Vector3 candDir = (dir * cosA + tan * sinA).normalized;
                float h = planet.data != null ? planet.data.QueryModifiedHeight(candDir) : radius;

                if (!found || h > bestH)
                {
                    found = true;
                    bestH = h;
                    bestDir = candDir;
                }
            }

            if (!found)
                bestH = radius;

            // QueryModifiedHeight 返回的是距球心的绝对半径（含地形 / 地基高度）
            float landR = Mathf.Max(bestH, radius * 0.9f) + 1.0f;
            return bestDir * landR;
        }

        /// <summary>
        /// 星球本地传送：和游戏重生 / 快速航行落地一样，同时改本地坐标与宇宙坐标，
        /// 清掉速度与残余外力，重置相机目标，避免下一帧被物理或导航拉回原位。
        /// </summary>
        private static void ApplyTeleport(PlanetData planet, Vector3 localPos, EMovementState state)
        {
            Player p = GameMain.mainPlayer;
            PlayerController ctl = p.controller;

            // 先清速度 / 外力 / 指令
            ctl.velocity = Vector3.zero;
            if (ctl.rigid != null)
                ctl.rigid.velocity = Vector3.zero;
            ctl.ClearForce();
            p.uVelocity = VectorLF3.zero;
            p.warpCommand = false;
            try
            {
                ctl.actionInspect.InspectNothing();
                p.ClearOrders();
            }
            catch
            {
            }

            Quaternion q = Maths.SphericalRotation(localPos, 0f);

            p.transform.localPosition = localPos;
            p.transform.localRotation = q;
            p.transform.localScale = Vector3.one;

            p.uPosition = planet.uPosition + (VectorLF3)(planet.runtimeRotation * localPos);
            p.uRotation = planet.runtimeRotation * q;

            if (p.cameraTarget != null)
            {
                p.cameraTarget.localPosition = Vector3.zero;
                p.cameraTarget.localRotation = Quaternion.identity;
            }

            ctl.movementStateInFrame = state;
            p.movementState = state;

            // 同步 relativePos / relativeRot（控制器 LateUpdate 会用它们由本地坐标反推 uPosition，
            // 跨星球传送后必须同步，否则会被拉回旧星球坐标）
            try
            {
                if (GameMain.data != null)
                    GameMain.data.DetermineRelative();
            }
            catch
            {
            }

            try
            {
                ctl.actionSail.ResetSailState();
            }
            catch
            {
            }
        }

        // ───────────────────────── 加载进度估算 ─────────────────────────

        private static float ModelingProgress(PlanetData planet)
        {
            if (planet != null && planet.loaded)
                return 1f;

            try
            {
                if (ModelingPlanetField != null && ModelingStageField != null &&
                    ReferenceEquals(ModelingPlanetField.GetValue(null), planet))
                {
                    int st = Convert.ToInt32(ModelingStageField.GetValue(null));
                    return Mathf.Clamp01((st + 0.25f) / 5f);
                }
            }
            catch
            {
            }

            if (planet != null && planet.data != null)
                return 0.6f;
            return planet != null && planet.loading ? 0.12f : 0.02f;
        }

        /// <summary>目标星系全部行星的模型加载进度（按已加载星球数 + 当前建模星球阶段）。</summary>
        private static float StarModelProgress(StarData star)
        {
            if (star == null || star.planetCount <= 0)
                return 1f;
            if (star.loaded)
                return 1f;

            int done = 0;
            float currentFrac = 0f;
            try
            {
                PlanetData modeling = ModelingPlanetField != null
                    ? ModelingPlanetField.GetValue(null) as PlanetData
                    : null;

                for (int i = 0; i < star.planetCount; i++)
                {
                    PlanetData pd = star.planets[i];
                    if (pd == null)
                    {
                        done++;
                        continue;
                    }
                    if (pd.loaded)
                    {
                        done++;
                    }
                    else if (modeling != null && ReferenceEquals(modeling, pd) && ModelingStageField != null)
                    {
                        int st = Convert.ToInt32(ModelingStageField.GetValue(null));
                        currentFrac = Mathf.Clamp01((st + 0.25f) / 5f);
                    }
                }
            }
            catch
            {
            }

            return Mathf.Clamp01((done + currentFrac) / star.planetCount);
        }

        private static void Tip(string text, bool sound = true)
        {
            try
            {
                UIRealtimeTip.Popup(text, sound);
            }
            catch
            {
            }
        }
    }
}
