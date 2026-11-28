using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace FactoryUndo
{
    // Turns off BlueprintTweaks' undo for this session and leaves its config untouched.
    internal static class BlueprintTweaksUndo
    {
        internal const string Guid = "org.kremnev8.plugin.BlueprintTweaks";

        private const string UndoNamespace = "BlueprintTweaks.FactoryUndo";

        internal static void Disable(Harmony harmony, ManualLogSource log)
        {
            if (
                !Chainloader.PluginInfos.TryGetValue(Guid, out PluginInfo plugin)
                || !plugin.Instance.Config.TryGetEntry("Features", "factoryUndo", out ConfigEntry<bool> enabled)
                || !enabled.Value
            )
            {
                return;
            }

            Type? undoManager = AccessTools.TypeByName($"{UndoNamespace}.UndoManager");
            MethodInfo? tryUndo = AccessTools.Method(undoManager, "TryUndo");
            MethodInfo? tryRedo = AccessTools.Method(undoManager, "TryRedo");
            if (tryUndo == null || tryRedo == null)
            {
                log.LogWarning("BlueprintTweaks' undo was not found, so it is still on");
                return;
            }

            foreach (MethodBase original in Harmony.GetAllPatchedMethods().ToList())
            {
                Patches patches = Harmony.GetPatchInfo(original);
                foreach (Patch patch in patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Transpilers).Concat(patches.Finalizers))
                {
                    if (patch.owner == Guid && patch.PatchMethod.DeclaringType?.Namespace == UndoNamespace)
                    {
                        harmony.Unpatch(original, patch.PatchMethod);
                    }
                }
            }

            var skip = new HarmonyMethod(typeof(BlueprintTweaksUndo), nameof(Skip));
            harmony.Patch(tryUndo, prefix: skip);
            harmony.Patch(tryRedo, prefix: skip);

            // CommonAPI adds its keys to the list in a prefix on the same method.
            var hideKeys = new HarmonyMethod(typeof(BlueprintTweaksUndo), nameof(HideKeys)) { priority = Priority.Last };
            harmony.Patch(AccessTools.Method(typeof(UIOptionWindow), "_OnCreate"), prefix: hideKeys);
        }

        private static bool Skip() => false;

        private static void HideKeys()
        {
            DSPGame.key.builtinKeys = DSPGame.key.builtinKeys.Where(key => key.name is not ("FactoryUndo" or "FactoryRedo")).ToArray();
        }
    }
}
