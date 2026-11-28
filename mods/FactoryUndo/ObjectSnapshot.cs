using System;
using System.Collections.Generic;

namespace FactoryUndo
{
    internal readonly struct Connection(int slot, bool isOutput, TrackedObject other, int otherSlot)
    {
        public readonly int Slot = slot;
        public readonly bool IsOutput = isOutput;
        public readonly TrackedObject Other = other;
        public readonly int OtherSlot = otherSlot;
    }

    // Everything needed to place a removed object again.
    internal sealed class ObjectSnapshot(PrebuildData prebuild, string? extraInfo, List<Connection> connections)
    {
        private readonly PrebuildData _prebuild = prebuild;

        public readonly string? ExtraInfo = extraInfo;
        public readonly List<Connection> Connections = connections;

        public static ObjectSnapshot Capture(FactoryHistory history, int objId, List<Connection> connections)
        {
            PlanetFactory factory = history.Factory;
            return objId > 0
                ? new ObjectSnapshot(FromEntity(factory, objId), factory.ReadExtraInfoOnEntity(objId), connections)
                : new ObjectSnapshot(FromPrebuild(factory, -objId), factory.ReadExtraInfoOnPrebuild(-objId), connections);
        }

        public static List<Connection> ReadConnections(FactoryHistory history, int objId)
        {
            List<Connection> connections = [];
            PlanetFactory factory = history.Factory;
            // OnAddonBuilt attaches monitors to the belt under them.
            if (PrefabOf(factory, objId)?.isMonitor == true)
            {
                return connections;
            }

            for (int slot = 0; slot < 16; slot++)
            {
                factory.ReadObjectConn(objId, slot, out bool isOutput, out int otherObjId, out int otherSlot);
                if (otherObjId != 0 && PrefabOf(factory, otherObjId)?.isMonitor != true)
                {
                    connections.Add(new Connection(slot, isOutput, history.Track(otherObjId), otherSlot));
                }
            }

            return connections;
        }

        // AddPrebuildData stores the parameters array by reference and SetNull clears it.
        public PrebuildData ToPrebuild()
        {
            PrebuildData prebuild = _prebuild;
            prebuild.parameters = (int[]?)_prebuild.parameters?.Clone()!;
            return prebuild;
        }

        private static PrefabDesc? PrefabOf(PlanetFactory factory, int objId)
        {
            short modelIndex = objId > 0 ? factory.entityPool[objId].modelIndex : factory.prebuildPool[-objId].modelIndex;
            return LDB.models.modelArray[modelIndex]?.prefabDesc;
        }

        private static PrebuildData FromPrebuild(PlanetFactory factory, int prebuildId)
        {
            ref PrebuildData source = ref factory.prebuildPool[prebuildId];
            return new PrebuildData
            {
                protoId = source.protoId,
                modelIndex = source.modelIndex,
                pos = source.pos,
                rot = source.rot,
                pos2 = source.pos2,
                rot2 = source.rot2,
                tilt = source.tilt,
                pickOffset = source.pickOffset,
                insertOffset = source.insertOffset,
                recipeId = source.recipeId,
                filterId = source.filterId,
                parameters = (int[]?)source.parameters?.Clone()!,
                paramCount = source.paramCount,
                content = source.content,
            };
        }

        // Follows the conversion PlanetFactory uses when a killed entity becomes a ruin prebuild.
        private static PrebuildData FromEntity(PlanetFactory factory, int entityId)
        {
            ref EntityData entity = ref factory.entityPool[entityId];
            BuildingParameters settings = BuildingParameters.zero;
            settings.CopyFromFactoryObject(entityId, factory, copyInserters: true, copyAllSettings: true);

            PrebuildData prebuild = new()
            {
                protoId = entity.protoId,
                modelIndex = entity.modelIndex,
                pos = entity.pos,
                rot = entity.rot,
                pos2 = entity.pos,
                rot2 = entity.rot,
                tilt = entity.tilt,
                recipeId = settings.recipeId,
                filterId = settings.filterId,
                content = settings.content,
            };
            settings.ToParamsArray(ref prebuild.parameters, ref prebuild.paramCount);

            if (entity.inserterId != 0)
            {
                ref InserterComponent inserter = ref factory.factorySystem.inserterPool[entity.inserterId];
                prebuild.pos2 = factory.factorySystem.inserterPosePool[entity.inserterId].pos2;
                prebuild.rot2 = factory.factorySystem.inserterPosePool[entity.inserterId].rot2;
                prebuild.pickOffset = inserter.pickOffset;
                prebuild.insertOffset = inserter.insertOffset;
            }

            PrefabDesc? desc = LDB.models.modelArray[entity.modelIndex]?.prefabDesc;
            if (desc != null && desc.minerType != EMinerType.None && desc.minerPeriod > 0)
            {
                ref MinerComponent miner = ref factory.factorySystem.minerPool[entity.minerId];
                int destination = 0;
                if (desc.isVeinCollector)
                {
                    prebuild.filterId = factory.transport.stationPool[entity.stationId].storage[0].itemId;
                    destination = 2048;
                    prebuild.InitParametersArray(miner.veinCount + 2048);
                    settings.ToParamsArray(ref prebuild.parameters, ref prebuild.paramCount);
                }
                else
                {
                    prebuild.filterId = (int)factory.entitySignPool[entityId].iconId0;
                    prebuild.InitParametersArray(miner.veinCount);
                }

                if (miner.veinCount > 0)
                {
                    Array.Copy(miner.veins, 0, prebuild.parameters, destination, miner.veinCount);
                }
            }

            return prebuild;
        }
    }
}
