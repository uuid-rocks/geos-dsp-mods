using System.Collections.Generic;

namespace FactoryUndo
{
    internal enum ReplayOutcome
    {
        Applied,
        NothingToApply,
        BlockedByItems,
    }

    internal static class Replayer
    {
        internal static ReplayOutcome Replay(FactoryHistory history, UndoStep step, bool undo)
        {
            bool applied = false;
            PlanetFactory factory = history.Factory;
            List<TrackedObject> removals = [];
            List<TrackedObject> restores = [];
            List<Change> upgrades = [];
            List<Change> reconfigurations = [];
            int count = step.Changes.Count;
            for (int i = 0; i < count; i++)
            {
                Change change = step.Changes[undo ? count - 1 - i : i];
                switch (change.Kind)
                {
                    case ChangeKind.Created:
                        (undo ? removals : restores).Add(change.Target);
                        break;
                    case ChangeKind.Removed:
                        (undo ? restores : removals).Add(change.Target);
                        break;
                    case ChangeKind.Upgraded:
                        upgrades.Add(change);
                        break;
                    case ChangeKind.Reconfigured:
                        reconfigurations.Add(change);
                        break;
                }
            }

            foreach (TrackedObject target in removals)
            {
                if (HoldsItems(factory, target.Id))
                {
                    return ReplayOutcome.BlockedByItems;
                }
            }

            Player player = GameMain.mainPlayer;
            PlayerAction_Build build = player.controller.actionBuild;
            build.SetFactoryReferences();
            build.SetToolsFactoryReferences();
            Recorder.Replaying = true;
            try
            {
                foreach (TrackedObject target in removals)
                {
                    if (target.Id != 0 && build.DoDismantleObject(target.Id))
                    {
                        applied = true;
                    }
                }

                List<TrackedObject> restored = [];
                foreach (TrackedObject target in restores)
                {
                    if (Restore(history, target, player))
                    {
                        restored.Add(target);
                        applied = true;
                    }
                }

                foreach (TrackedObject target in restored)
                {
                    Reconnect(factory, target);
                }

                foreach (TrackedObject target in restored)
                {
                    FinishRestore(factory, target);
                }

                // Blueprint paste upgrades a covered belt and then dismantles it, so the belt must exist again first.
                foreach (Change change in upgrades)
                {
                    ItemProto? item = LDB.items.Select(undo ? change.FromProtoId : change.ToProtoId);
                    if (change.Target.Id != 0 && item != null && build.DoUpgradeObject(change.Target.Id, item.Grade, 0, out _))
                    {
                        applied = true;
                    }
                }

                if (upgrades.Count > 0)
                {
                    factory.planet.physics.SetPlanetPhysicsColliderDirty();
                }

                foreach (Change change in reconfigurations)
                {
                    int objId = change.Target.Id;
                    SettingsSnapshot? current = objId != 0 ? SettingsSnapshot.Capture(factory, objId) : null;
                    if (current != null && change.Settings!.Restore(factory, objId))
                    {
                        change.Settings = current;
                        applied = true;
                    }
                }
            }
            finally
            {
                Recorder.Replaying = false;
            }

            if (!applied)
            {
                return ReplayOutcome.NothingToApply;
            }

            MovePathStart(build, undo ? step.PathAfter : step.PathBefore, undo ? step.PathBefore : step.PathAfter);
            return ReplayOutcome.Applied;
        }

        // Moves the belt tool's start only while it still extends from where this step left it.
        private static void MovePathStart(PlayerAction_Build build, PathStart? from, PathStart? to)
        {
            BuildTool_Path tool = build.pathTool;
            if (from == null || to == null || build.activeTool != tool || tool.controller.cmd.stage != 1 || tool.startTarget != from.Position)
            {
                return;
            }

            tool.startObjectId = to.Target?.Id ?? 0;
            tool.startNearestAddonAreaIdx = to.NearestAddonAreaIdx;
            tool.startTarget = to.Position;
            tool.startTilt = to.Tilt;
        }

        private static bool HoldsItems(PlanetFactory factory, int objId)
        {
            if (objId <= 0)
            {
                return false;
            }

            ref EntityData entity = ref factory.entityPool[objId];
            if (entity.storageId != 0 && !factory.factoryStorage.storagePool[entity.storageId].isEmpty)
            {
                return true;
            }

            if (entity.tankId != 0 && factory.factoryStorage.tankPool[entity.tankId].fluidCount > 0)
            {
                return true;
            }

            StationComponent? station = entity.stationId != 0 ? factory.transport.stationPool[entity.stationId] : null;
            if (station == null)
            {
                return false;
            }

            if (station.workDroneCount > 0 || station.workShipCount > 0)
            {
                return true;
            }

            foreach (StationStore store in station.storage)
            {
                if (store.count > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Restore(FactoryHistory history, TrackedObject target, Player player)
        {
            if (target.Id != 0 || target.Snapshot == null)
            {
                return false;
            }

            PrebuildData prebuild = target.Snapshot.ToPrebuild();
            int itemId = prebuild.protoId;
            int itemCount = 1;
            if (player.inhandItemId == itemId && player.inhandItemCount > 0)
            {
                player.UseHandItems(itemCount, out _);
            }
            else
            {
                player.package.TakeTailItems(ref itemId, ref itemCount, out _);
            }

            prebuild.itemRequired = itemCount == 1 ? 0 : 1;
            int prebuildId = history.Factory.AddPrebuildDataWithComponents(prebuild);
            if (prebuildId == 0)
            {
                return false;
            }

            history.Bind(target, -prebuildId);
            if (!string.IsNullOrEmpty(target.Snapshot.ExtraInfo))
            {
                history.Factory.WriteExtraInfoOnPrebuild(prebuildId, target.Snapshot.ExtraInfo);
            }

            return true;
        }

        private static void Reconnect(PlanetFactory factory, TrackedObject target)
        {
            bool isBelt = LDB.models.modelArray[factory.prebuildPool[-target.Id].modelIndex]?.prefabDesc?.isBelt == true;
            foreach (Connection connection in target.Snapshot!.Connections)
            {
                int otherId = connection.Other.Id;
                // OnBeltBuilt reattaches built sorters at their original offset only while they have no target.
                if (otherId == 0 || (isBelt && otherId > 0 && factory.entityPool[otherId].inserterId != 0))
                {
                    continue;
                }

                factory.ReadObjectConn(target.Id, connection.Slot, out _, out int currentOther, out _);
                factory.ReadObjectConn(otherId, connection.OtherSlot, out _, out int otherCurrent, out _);
                if (currentOther == 0 && otherCurrent == 0)
                {
                    factory.WriteObjectConn(target.Id, connection.Slot, connection.IsOutput, otherId, connection.OtherSlot);
                }
            }
        }

        private static void FinishRestore(PlanetFactory factory, TrackedObject target)
        {
            int prebuildId = -target.Id;
            factory.PostRefreshPrebuildDisplay(prebuildId);
            PrefabDesc? desc = LDB.models.modelArray[factory.prebuildPool[prebuildId].modelIndex]?.prefabDesc;
            if (desc != null && desc.isStorage && !desc.isBattleBase)
            {
                factory.transport.RefreshDispenserOnStoragePrebuildBuild(target.Id);
            }
        }
    }
}
