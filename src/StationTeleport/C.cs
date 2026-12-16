namespace StationTeleport
{
    internal static class C
    {
        public const string Guid = "com.psd.stationteleport";
        public const string Name = "物流站传送按钮";
        public const string Version = "1.5.0";

        // ───────────────────────── 曲率聚焦透镜：物品 / 配方 / 科技 ─────────────────────────

        /// <summary>曲率聚焦透镜物品 id（避开原版 1000~6006 与常见 MOD 已占用段 8000/8150/8200/8201）。</summary>
        public const int LensItemId = 8250;

        /// <summary>曲率聚焦透镜配方 id（原版配方 1~162，避开 300/330~332/351 等 MOD 已占用 id）。</summary>
        public const int LensRecipeId = 360;

        /// <summary>解锁该配方的科技节点 id（主科技树必须 &lt; 2000；1998/1999/2999 已被其它 MOD 占用）。</summary>
        public const int LensTechId = 1997;

        /// <summary>物品 / 配方在物品面板的格位：紧接「引力透镜 1312」之后。</summary>
        public const int LensGridIndex = 1313;

        /// <summary>配方加工耗时（tick，60 = 1 秒）：4 秒。</summary>
        public const int LensTimeSpend = 240;

        public const int LensStackSize = 100;

        /// <summary>配方原料（原版物品 id）：空间翘曲器 ×1 + 黑雾引力透镜 ×1 → 曲率聚焦透镜 ×1。</summary>
        public const int WarperItemId = 1210;
        public const int DarkFogLensItemId = 1211;

        /// <summary>锚点科技反查用的原版配方 id：79 = 空间翘曲器（高级），78 = 空间翘曲器。</summary>
        public const int AdvancedWarperRecipeId = 79;
        public const int WarperRecipeId = 78;

        /// <summary>科技研究材料：粒子矩阵 (6004) + 引力矩阵 (6005)。</summary>
        public const int MatrixEnergyId = 6004;
        public const int MatrixGravityId = 6005;
        public const int LensTechItemPoints = 10;

        // 本地化 key（CommonAPI ProtoRegistry 注册中英文）
        public const string LItemName = "StationTeleport.Item.Lens.Name";
        public const string LItemDesc = "StationTeleport.Item.Lens.Desc";
        public const string LRecipeName = "StationTeleport.Recipe.Lens.Name";
        public const string LRecipeDesc = "StationTeleport.Recipe.Lens.Desc";
        public const string LTechName = "StationTeleport.Tech.Lens.Name";
        public const string LTechDesc = "StationTeleport.Tech.Lens.Desc";
        public const string LTechConclusion = "StationTeleport.Tech.Lens.Conclusion";
        public const string LStarmapBtn = "StationTeleport.UI.PlanetTeleport";

        /// <summary>新按钮在列表行右侧 button-group 里的名字（用于重复注入时复用）。</summary>
        public const string ButtonName = "station-teleport-button";

        /// <summary>
        /// 新按钮相对 button-group 右边缘的锚点位置。
        ///
        /// 原版预制体（level0 / station-entry-prefab）实测：
        ///   行宽 = left-group 850 - 6 = 844
        ///   button-group：anchor/pivot 右中，anchoredPosition=(-16,0)，size=(60,24)
        ///     ├─ track-button (viewToTargetButton)：x=0   → 占行内 [812, 828]
        ///     └─ fill-button  (fillNecessaryButton) ：x=-32 → 占行内 [780, 796]
        ///   power-group：x=620..720
        /// 所以 fill-button 左侧 [720, 780] 有 60 px 空位。新按钮宽 42、高 20，
        /// 右边缘放在 -52 → 占行内 [734, 776]，离电力组 14 px、离 fill-button 4 px。
        /// </summary>
        public const float ButtonX = -52f;
        public const float ButtonW = 42f;
        public const float ButtonH = 20f;
        public const int ButtonFontSize = 13;

        /// <summary>落到目标站附近时，沿星球表面离开站体中心的距离（米）。</summary>
        public const float LandDistance = 40f;

        /// <summary>跨星系预加载等待超时（秒，现实时间）。</summary>
        public const float TravelTimeout = 120f;

        /// <summary>通道开启后停留多久立刻传送（秒，现实时间）。</summary>
        public const float CompleteHold = 0.10f;

        /// <summary>通道蓄能的最短表现时长（秒，现实时间）：数据提前就绪也至少让机甲激光动作播这么久。</summary>
        public const float PortalMinTime = 0.95f;

        /// <summary>
        /// 星图点击「空间传送」后：关闭星图界面、等待视角模式离开星图（EViewMode.Starmap）之外，
        /// 再额外等这么久（秒，现实时间，约 3~4 帧）让镜头真正回到机甲，才开始生成空间通道特效。
        /// </summary>
        public const float ViewReturnHold = 0.06f;

        /// <summary>传送完成后通道消散时长（秒，现实时间）。</summary>
        public const float PortalFadeOut = 0.45f;

        /// <summary>空间通道中心在机甲前方多远（米，沿地表切线方向）。</summary>
        public const float PortalForward = 6.5f;

        /// <summary>空间通道中心离机甲脚下地面多高（米）。</summary>
        public const float PortalUp = 1.9f;

        /// <summary>空间通道的世界半径（米），按相机投影换算成屏幕大小，随镜头远近缩放。</summary>
        public const float PortalRadius = 2.2f;

        /// <summary>屏幕上的最小 / 最大半径（Canvas 单位），避免镜头过远过近时过大过小。</summary>
        public const float PortalMinPx = 88f;
        public const float PortalMaxPx = 240f;

        /// <summary>通道生成中的标题文字。</summary>
        public const string PortalTitle = "空间通道生成中";

        /// <summary>目标数据加载完成、通道完全开启时的标题文字。</summary>
        public const string PortalCompleteTitle = "空间通道已开启";
    }
}
