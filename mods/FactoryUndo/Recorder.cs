using System.Collections.Generic;
using HarmonyLib;
using NebulaAPI;

namespace FactoryUndo
{
    // Records changes at the PlanetFactory calls that every build tool goes through.
    [HarmonyPatch]
    internal static class Recorder
    {
        private const int MaxHistory = 200;

        private static readonly Dictionary<PlanetFactory, FactoryHistory> Histories = [];

        // Connections of objects that a build tool rewires onto their replacement before dismantling them.
        private static readonly Dictionary<int, List<Connection>> CoverConnections = [];

        private static FactoryHistory? _openHistory;
        private static UndoStep? _openStep;
        private static int _holdId;

        internal static bool Replaying;

        private static bool IsTracking => !DSPGame.IsMenuDemo && !NebulaModAPI.IsMultiplayerActive;

        private static bool IsRecording => !Replaying && IsTracking;

        internal static FactoryHistory? Find(PlanetFactory factory)
        {
            lock (Histories)
            {
                return Histories.TryGetValue(factory, out FactoryHistory history) ? history : null;
            }
        }

        internal static void EndFrame()
        {
            Flush();
            CoverConnections.Clear();
            if (GameMain.isRunning && !VFInput._buildConfirm.pressing)
            {
                _holdId++;
            }
        }

        internal static void Clear()
        {
            _openHistory = null;
            _openStep = null;
            CoverConnections.Clear();
            lock (Histories)
            {
                Histories.Clear();
            }
        }

        private static FactoryHistory HistoryOf(PlanetFactory factory)
        {
            lock (Histories)
            {
                if (!Histories.TryGetValue(factory, out FactoryHistory history))
                {
                    history = new FactoryHistory(factory);
                    Histories[factory] = history;
                }

                return history;
            }
        }

        private static bool Exists(PlanetFactory factory, int objId) => objId switch
        {
            > 0 => factory.entityPool[objId].id == objId,
            < 0 => factory.prebuildPool[-objId].id == -objId,
            _ => false,
        };

        private static void Record(FactoryHistory history, Change change)
        {
            if (_openHistory != history)
            {
                Flush();
            }

            _openHistory = history;
            _openStep ??= new UndoStep(VFInput._buildConfirm.pressing ? _holdId : null);
            _openStep.Changes.Add(change);
        }

        private static void Flush()
        {
            if (_openStep == null || _openHistory == null)
            {
                return;
            }

            UndoStep step = _openStep;
            FactoryHistory history = _openHistory;
            _openStep = null;
            _openHistory = null;

            List<UndoStep> undo = history.Undo;
            if (step.HoldId != null && undo.Count > 0 && undo[undo.Count - 1].HoldId == step.HoldId)
            {
                undo[undo.Count - 1].Changes.AddRange(step.Changes);
            }
            else
            {
                undo.Add(step);
            }

            history.Redo.Clear();
            if (undo.Count > MaxHistory)
            {
                undo.RemoveRange(0, undo.Count - MaxHistory);
            }
        }

        private static void CaptureCover(PlanetFactory factory, int coverObjId)
        {
            if (IsTracking && Exists(factory, coverObjId))
            {
                CoverConnections[coverObjId] = ObjectSnapshot.ReadConnections(HistoryOf(factory), coverObjId);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(BuildTool_Path), nameof(BuildTool_Path.CreatePrebuilds))]
        private static void BeforePathBuild(BuildTool_Path __instance, out PathStart? __state)
        {
            foreach (BuildPreview preview in __instance.buildPreviews)
            {
                if (preview.willRemoveCover)
                {
                    CaptureCover(__instance.factory, preview.coverObjId);
                }
            }

            __state = IsRecording ? StartOf(__instance) : null;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(BuildTool_Path), nameof(BuildTool_Path.CreatePrebuilds))]
        private static void AfterPathBuild(BuildTool_Path __instance, PathStart? __state)
        {
            if (__state != null && _openStep != null && _openHistory?.Factory == __instance.factory)
            {
                _openStep.PathBefore = __state;
                // Stage 1 means the tool keeps extending from the end of the new segment.
                _openStep.PathAfter = __instance.controller.cmd.stage == 1 ? StartOf(__instance) : null;
            }
        }

        private static PathStart StartOf(BuildTool_Path tool) => new(
            tool.startObjectId != 0 ? HistoryOf(tool.factory).Track(tool.startObjectId) : null,
            tool.startNearestAddonAreaIdx,
            tool.startTarget,
            tool.startTilt);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(BuildTool_Inserter), nameof(BuildTool_Inserter.CreatePrebuilds))]
        private static void BeforeInserterBuild(BuildTool_Inserter __instance)
        {
            foreach (BuildPreview preview in __instance.buildPreviews)
            {
                if (preview.willRemoveCover)
                {
                    CaptureCover(__instance.factory, preview.coverObjId);
                }
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(BuildTool_BlueprintPaste), nameof(BuildTool_BlueprintPaste.CreatePrebuilds))]
        private static void BeforeBlueprintBuild(BuildTool_BlueprintPaste __instance)
        {
            for (int i = 0; i < __instance.bpCursor; i++)
            {
                CaptureCover(__instance.factory, __instance.bpPool[i].coverObjId);
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(PlanetFactory), nameof(PlanetFactory.AddPrebuildDataWithComponents))]
        private static void AfterAddPrebuild(PlanetFactory __instance, ref PrebuildData prebuild, int __result)
        {
            // Destroyed prebuilds are ruins left by enemy attacks.
            if (__result != 0 && !prebuild.isDestroyed && IsRecording)
            {
                FactoryHistory history = HistoryOf(__instance);
                Record(history, new Change(ChangeKind.Created, history.Track(-__result)));
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(PlanetFactory), nameof(PlanetFactory.AddEntityDataWithComponents))]
        private static void AfterAddEntity(PlanetFactory __instance, int prebuildId, int __result)
        {
            if (__result != 0 && prebuildId > 0)
            {
                Find(__instance)?.Move(-prebuildId, __result);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlanetFactory), nameof(PlanetFactory.RemoveEntityWithComponents))]
        private static void BeforeRemoveEntity(PlanetFactory __instance, int id)
        {
            Find(__instance)?.Forget(id);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlanetFactory), nameof(PlanetFactory.RemovePrebuildWithComponents))]
        private static void BeforeRemovePrebuild(PlanetFactory __instance, int id)
        {
            Find(__instance)?.Forget(-id);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlanetFactory), nameof(PlanetFactory.DismantleFinally))]
        private static void BeforeDismantle(PlanetFactory __instance, int objId)
        {
            if (!IsTracking || !Exists(__instance, objId))
            {
                return;
            }

            FactoryHistory history = HistoryOf(__instance);
            TrackedObject target = history.Track(objId);
            if (!CoverConnections.TryGetValue(objId, out List<Connection> connections))
            {
                connections = ObjectSnapshot.ReadConnections(history, objId);
            }

            target.Snapshot = ObjectSnapshot.Capture(history, objId, connections);
            if (!Replaying)
            {
                Record(history, new Change(ChangeKind.Removed, target));
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlanetFactory), nameof(PlanetFactory.UpgradeFinally))]
        private static void BeforeUpgrade(PlanetFactory __instance, int objId, ItemProto replace_item_proto)
        {
            if (IsRecording && replace_item_proto != null && Exists(__instance, objId))
            {
                FactoryHistory history = HistoryOf(__instance);
                int fromProtoId = objId > 0 ? __instance.entityPool[objId].protoId : __instance.prebuildPool[-objId].protoId;
                Record(history, new Change(ChangeKind.Upgraded, history.Track(objId))
                {
                    FromProtoId = fromProtoId,
                    ToProtoId = replace_item_proto.ID,
                });
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(BuildingParameters), nameof(BuildingParameters.PasteToFactoryObject))]
        private static void BeforePasteSettings(int objectId, PlanetFactory factory, out SettingsSnapshot? __state)
        {
            __state = IsRecording && Exists(factory, objectId) ? SettingsSnapshot.Capture(factory, objectId) : null;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(BuildingParameters), nameof(BuildingParameters.PasteToFactoryObject))]
        private static void AfterPasteSettings(bool __result, int objectId, PlanetFactory factory, SettingsSnapshot? __state)
        {
            if (__result && __state != null)
            {
                FactoryHistory history = HistoryOf(factory);
                Record(history, new Change(ChangeKind.Reconfigured, history.Track(objectId)) { Settings = __state });
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(GameMain), nameof(GameMain.End))]
        private static void BeforeGameEnd()
        {
            Clear();
        }
    }
}
