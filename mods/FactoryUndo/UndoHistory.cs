using System.Collections.Generic;
using UnityEngine;

namespace FactoryUndo
{
    internal enum ChangeKind
    {
        Created,
        Removed,
        Upgraded,
        Reconfigured,
    }

    // An object followed across its prebuild, entity, removed, and restored states.
    internal sealed class TrackedObject
    {
        // Entity id when positive, prebuild id when negative, 0 while the object does not exist.
        public int Id;
        public ObjectSnapshot? Snapshot;
    }

    internal sealed class Change(ChangeKind kind, TrackedObject target)
    {
        public readonly ChangeKind Kind = kind;
        public readonly TrackedObject Target = target;
        public int FromProtoId;
        public int ToProtoId;
        public SettingsSnapshot? Settings;
    }

    // The point BuildTool_Path extends the next belt segment from.
    internal sealed class PathStart(TrackedObject? target, int nearestAddonAreaIdx, Vector3 position, float tilt)
    {
        public readonly TrackedObject? Target = target;
        public readonly int NearestAddonAreaIdx = nearestAddonAreaIdx;
        public readonly Vector3 Position = position;
        public readonly float Tilt = tilt;
    }

    internal sealed class UndoStep(int? holdId)
    {
        public readonly int? HoldId = holdId;
        public readonly List<Change> Changes = [];
        public PathStart? PathBefore;
        public PathStart? PathAfter;
    }

    internal sealed class FactoryHistory(PlanetFactory factory)
    {
        public readonly PlanetFactory Factory = factory;
        public readonly List<UndoStep> Undo = [];
        public readonly List<UndoStep> Redo = [];

        private readonly Dictionary<int, TrackedObject> _live = [];

        public TrackedObject Track(int objId)
        {
            lock (_live)
            {
                if (!_live.TryGetValue(objId, out TrackedObject target))
                {
                    target = new TrackedObject { Id = objId };
                    _live[objId] = target;
                }

                return target;
            }
        }

        public void Bind(TrackedObject target, int objId)
        {
            lock (_live)
            {
                target.Id = objId;
                _live[objId] = target;
            }
        }

        public void Move(int fromId, int toId)
        {
            lock (_live)
            {
                if (_live.TryGetValue(fromId, out TrackedObject target))
                {
                    _live.Remove(fromId);
                    target.Id = toId;
                    _live[toId] = target;
                }
            }
        }

        public void Forget(int objId)
        {
            lock (_live)
            {
                if (_live.TryGetValue(objId, out TrackedObject target))
                {
                    _live.Remove(objId);
                    target.Id = 0;
                }
            }
        }
    }
}
