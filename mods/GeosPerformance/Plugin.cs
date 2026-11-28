using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GeosPerformance
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    // Update runs after the game's scripts that change belts and cargo.
    [DefaultExecutionOrder(31000)]
    public class Plugin : BaseUnityPlugin
    {
        private static ConfigEntry<bool> _cullCargo = null!;
        private static ConfigEntry<bool> _cullBelts = null!;
        private static ConfigEntry<bool> _distantItemShadows = null!;
        private static bool _failed;
        internal static ManualLogSource Log = null!;
        private Harmony? _harmony;

        private void Awake()
        {
            Log = Logger;
            _cullCargo = Config.Bind("Rendering", "CullCargo", true, "Draw only the items on belts that the camera can see.");
            _cullBelts = Config.Bind("Rendering", "CullBelts", true, "Draw only the belts that the camera can see.");
            _distantItemShadows = Config.Bind("Rendering", "DistantItemShadows", false, "Draw shadows of items on belts more than about 120 m away. Their shadows are a few pixels across, and drawing them costs about 10 fps in a large factory.");
            RenderScaleOption.Setting = Config.Bind("Rendering", "RenderScale", 1f, new ConfigDescription("Resolution the world renders at, as a fraction of the screen resolution. The UI always renders at the screen resolution. Also in the game's video settings.", new AcceptableValueRange<float>(0.5f, 1f)));
            _cullCargo.SettingChanged += (_, _) => ApplySettings();
            _cullBelts.SettingChanged += (_, _) => ApplySettings();
            _distantItemShadows.SettingChanged += (_, _) => ApplySettings();
            RenderScaleOption.Setting.SettingChanged += (_, _) => ApplySettings();
            ApplySettings();

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            try
            {
                _harmony.PatchAll(typeof(CargoCulling));
                _harmony.PatchAll(typeof(BeltCulling));
                _harmony.PatchAll(typeof(FrameCulling));
                _harmony.PatchAll(typeof(Picking));
                _harmony.PatchAll(typeof(AnimUploads));
                _harmony.PatchAll(typeof(RenderScaleOption));
                EntityCulling.Patch(_harmony);
                FrameCulling.Install(Logger);
                RenderScale.Install(this);
            }
            catch
            {
                RenderScale.Uninstall();
                FrameCulling.Uninstall();
                _harmony.UnpatchSelf();
                _harmony = null;
                throw;
            }
            Logger.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded");
        }

        private static void ApplySettings()
        {
            CargoCulling.Enabled = _cullCargo.Value && !_failed;
            BeltCulling.Enabled = _cullBelts.Value && !_failed;
            EntityCulling.Enabled = !_failed;
            CargoCulling.DistantShadows = _distantItemShadows.Value;
            RenderScale.Scale = RenderScaleOption.Setting.Value;
        }

        /// <summary>Turns culling off for the session after an unexpected failure, leaving the saved settings alone.</summary>
        internal static void DisableCulling()
        {
            _failed = true;
            CargoCulling.Enabled = false;
            BeltCulling.Enabled = false;
            EntityCulling.Enabled = false;
        }

        private void Update()
        {
            Workers.BeginBatch();
            try
            {
                EntityCulling.BeginFrame();
                FrameCulling.BeginFrame();
            }
            finally
            {
                Workers.EndBatch();
            }
        }

        private void OnDestroy()
        {
            RenderScale.Uninstall();
            FrameCulling.Uninstall();
            _harmony?.UnpatchSelf();
            _harmony = null;
        }
    }
}
