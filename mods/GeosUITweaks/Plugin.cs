using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

namespace GeosUITweaks
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public class Plugin : BaseUnityPlugin
    {
        internal static ConfigEntry<bool> ShowWarningPlanets = null!;

        private Harmony? _harmony;

        private void Awake()
        {
            ShowWarningPlanets = Config.Bind(
                "Warnings",
                "ShowWarningPlanets",
                true,
                "Hovering over a warning lists the planets it's on."
            );
            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            try
            {
                _harmony.PatchAll(typeof(WarningPlanetsPatch));
            }
            catch
            {
                _harmony.UnpatchSelf();
                _harmony = null;
                throw;
            }
            Logger.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
            _harmony = null;
        }
    }
}
