namespace FactoryUndo
{
    // One object's settings. PasteToFactoryObject can only turn some options on, so Restore clears or sets those itself.
    internal sealed class SettingsSnapshot
    {
        // Offsets of a station's settings in BuildingParameters.parameters.
        private const int StationSettings = 320;
        private const int StationDroneAutoReplenish = StationSettings + 10;
        private const int StationShipAutoReplenish = StationSettings + 11;

        private BuildingParameters _parameters;

        private SettingsSnapshot(BuildingParameters parameters)
        {
            _parameters = parameters;
        }

        public static SettingsSnapshot? Capture(PlanetFactory factory, int objId)
        {
            BuildingParameters parameters = BuildingParameters.zero;
            return parameters.CopyFromFactoryObject(objId, factory, copyInserters: false) ? new SettingsSnapshot(parameters) : null;
        }

        public bool Restore(PlanetFactory factory, int objId)
        {
            if (objId < 0)
            {
                // PasteToFactoryObject rejects a ghost's empty recipe.
                ref PrebuildData prebuild = ref factory.prebuildPool[-objId];
                prebuild.recipeId = _parameters.recipeId;
                prebuild.filterId = _parameters.filterId;
                prebuild.content = _parameters.content;
                _parameters.ToParamsArray(ref prebuild.parameters, ref prebuild.paramCount);
                return true;
            }

            ref EntityData entity = ref factory.entityPool[objId];
            if (entity.splitterId != 0)
            {
                factory.cargoTraffic.splitterPool[entity.splitterId].UnsetPriority();
            }

            if (entity.storageId != 0 && (_parameters.type == BuildingType.BattleBase || (_parameters.type == BuildingType.Storage && entity.protoId == _parameters.itemId)))
            {
                StorageComponent storage = factory.factoryStorage.storagePool[entity.storageId];
                for (int grid = 0; grid < storage.size; grid++)
                {
                    storage.SetFilter(grid, 0);
                }
            }

            bool restored = _parameters.PasteToFactoryObject(objId, factory);
            int[]? parameters = _parameters.parameters;
            if (entity.assemblerId != 0 && parameters is { Length: > 0 })
            {
                factory.factorySystem.assemblerPool[entity.assemblerId].forceAccMode = parameters[0] > 0;
                restored = true;
            }

            StationComponent? station = entity.stationId != 0 ? factory.transport.stationPool[entity.stationId] : null;
            if (station != null && !station.isVeinCollector && parameters != null && parameters.Length > StationShipAutoReplenish && parameters[StationSettings] > 0)
            {
                station.droneAutoReplenish = parameters[StationDroneAutoReplenish] > 0;
                station.shipAutoReplenish = parameters[StationShipAutoReplenish] > 0;
                restored = true;
            }

            return restored;
        }
    }
}
