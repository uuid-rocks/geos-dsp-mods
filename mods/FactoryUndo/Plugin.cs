using System.Collections.Generic;
using BepInEx;
using CommonAPI;
using CommonAPI.Systems;
using CommonAPI.Systems.ModLocalization;
using HarmonyLib;
using NebulaAPI;
using UnityEngine;

namespace FactoryUndo
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    [BepInDependency(CommonAPIPlugin.GUID)]
    [BepInDependency(NebulaModAPI.API_GUID)]
    [BepInDependency(BlueprintTweaksUndo.Guid, BepInDependency.DependencyFlags.SoftDependency)]
    [CommonAPISubmoduleDependency(nameof(CustomKeyBindSystem), nameof(LocalizationModule))]
    public class Plugin : BaseUnityPlugin
    {
        private const string NothingToUndoText = "GeosFactoryUndoNothingToUndo";
        private const string NothingToRedoText = "GeosFactoryUndoNothingToRedo";
        private const string UndoBlockedText = "GeosFactoryUndoUndoBlocked";
        private const string RedoBlockedText = "GeosFactoryUndoRedoBlocked";

        private PressKeyBind _undoKey = null!;
        private PressKeyBind _redoKey = null!;
        private Harmony? _harmony;

        private void Awake()
        {
            // BlueprintTweaks registers keys named FactoryUndo and FactoryRedo.
            _undoKey = CustomKeyBindSystem.RegisterKeyBindWithReturn<PressKeyBind>(new BuiltinKey
            {
                key = new CombineKey((int)KeyCode.Z, CombineKey.CTRL_COMB, ECombineKeyAction.OnceClick, false),
                conflictGroup = KeyBindConflict.KEYBOARD_KEYBIND | KeyBindConflict.BUILD_MODE_1,
                name = "GeosFactoryUndo",
                canOverride = true,
            });
            _redoKey = CustomKeyBindSystem.RegisterKeyBindWithReturn<PressKeyBind>(new BuiltinKey
            {
                key = new CombineKey((int)KeyCode.Z, CombineKey.CTRL_COMB | CombineKey.SHIFT_COMB, ECombineKeyAction.OnceClick, false),
                conflictGroup = KeyBindConflict.KEYBOARD_KEYBIND | KeyBindConflict.BUILD_MODE_1,
                name = "GeosFactoryRedo",
                canOverride = true,
            });
            LocalizationModule.RegisterTranslation("KEYGeosFactoryUndo", "Undo factory change", "撤销工厂操作", "");
            LocalizationModule.RegisterTranslation("KEYGeosFactoryRedo", "Redo factory change", "重做工厂操作", "");
            LocalizationModule.RegisterTranslation(NothingToUndoText, "Nothing to undo", "没有可撤销的操作", "");
            LocalizationModule.RegisterTranslation(NothingToRedoText, "Nothing to redo", "没有可重做的操作", "");
            LocalizationModule.RegisterTranslation(UndoBlockedText, "Undo blocked: a storage, tank, or station still holds items", "无法撤销：储物仓、储液罐或物流运输站内仍有物品", "");
            LocalizationModule.RegisterTranslation(RedoBlockedText, "Redo blocked: a storage, tank, or station still holds items", "无法重做：储物仓、储液罐或物流运输站内仍有物品", "");

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll(typeof(Recorder));
            BlueprintTweaksUndo.Disable(_harmony, Logger);
            Logger.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
            _harmony = null;
            Recorder.Clear();
        }

        private void Update()
        {
            Recorder.EndFrame();

            if (
                VFInput.inputing
                || !GameMain.isRunning
                || NebulaModAPI.IsMultiplayerActive
                || GameMain.isPaused
                || GameMain.instance.isMenuDemo
                || GameMain.inOtherScene
                || GameMain.mainPlayer.respawning
                || VFInput.inFullscreenGUI
                // A held build button means a tool is mid-drag.
                || VFInput._buildConfirm.pressing
            )
            {
                return;
            }

            if (_undoKey.keyValue)
            {
                Run(undo: true);
            }
            else if (_redoKey.keyValue)
            {
                Run(undo: false);
            }
        }

        private static void Run(bool undo)
        {
            PlanetData? planet = GameMain.localPlanet;
            if (planet?.factory == null || !planet.factoryLoaded)
            {
                return;
            }

            FactoryHistory? history = Recorder.Find(planet.factory);
            if (history != null)
            {
                List<UndoStep> from = undo ? history.Undo : history.Redo;
                List<UndoStep> to = undo ? history.Redo : history.Undo;
                while (from.Count > 0)
                {
                    UndoStep step = from[from.Count - 1];
                    ReplayOutcome outcome = Replayer.Replay(history, step, undo);
                    if (outcome == ReplayOutcome.BlockedByItems)
                    {
                        UIRealtimeTip.Popup((undo ? UndoBlockedText : RedoBlockedText).Translate(), sound: false);
                        return;
                    }

                    from.RemoveAt(from.Count - 1);
                    if (outcome == ReplayOutcome.Applied)
                    {
                        to.Add(step);
                        return;
                    }
                }
            }

            UIRealtimeTip.Popup((undo ? NothingToUndoText : NothingToRedoText).Translate(), sound: false);
        }
    }
}
