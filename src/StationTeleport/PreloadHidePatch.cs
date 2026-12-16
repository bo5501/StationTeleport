using HarmonyLib;

namespace StationTeleport
{
    /// <summary>
    /// 星球模型创建时（建模 stage 1）会通过 UniverseSimulator.SetPlanetSimulator 注册模拟器。
    /// 跨星系预加载期间目标星系还不是本地星系，原版不会把它注册进 planetSimulators，
    /// 新创建的星球 GameObject 会留在场景原点并渲染；这里在创建瞬间把它隐藏，
    /// 等真正切星系时再由 StationTeleport.ExecuteWarp 统一注册并激活。
    /// </summary>
    [HarmonyPatch(typeof(UniverseSimulator), "SetPlanetSimulator")]
    internal static class PreloadHidePatch
    {
        private static void Postfix(PlanetSimulator sim, PlanetData planet)
        {
            StationTeleport.OnPlanetSimulatorCreated(sim, planet);
        }
    }
}
