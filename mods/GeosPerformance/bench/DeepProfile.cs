using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;

namespace GeosPerfBench
{
    /// <summary>Totals the game's own main-thread profiler samples (DeepProfiler) per scope while <see cref="Active"/>.</summary>
    [HarmonyPatch]
    internal static class DeepProfile
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly Dictionary<string, (double self, double total, long count)> Scopes = new();
        private static readonly Dictionary<int, string> Paths = new();
        private static double[] _child = new double[1024];
        private static int _frames;
        public static bool Active;

        public static void Reset()
        {
            Scopes.Clear();
            _frames = 0;
        }

        [HarmonyPatch(typeof(DeepProfiler), nameof(DeepProfiler.FrameResetLite))]
        [HarmonyPrefix]
        private static void Collect()
        {
            if (!Active || !DeepProfiler.inited) return;
            var pool = DeepProfiler.samplePools[0];
            int n = DeepProfiler.sampleCursors[0].value;
            if (_child.Length < n) _child = new double[n * 2];
            System.Array.Clear(_child, 0, n);
            double ms = 1000.0 / DeepProfiler.counterFrequency;
            for (int i = 1; i < n; i++)
            {
                ref var s = ref pool[i];
                double t = (s.endCounter - s.startCounter) * ms;
                if (s.parentId > 0 && s.parentId < n) _child[s.parentId] += t;
            }
            Paths.Clear();
            for (int i = 1; i < n; i++)
            {
                ref var s = ref pool[i];
                string parent = s.parentId > 0 && Paths.TryGetValue(s.parentId, out var p) ? p : "";
                string path = parent.Length == 0 ? s.type.ToString() : parent + "/" + s.type;
                Paths[i] = path;
                double t = (s.endCounter - s.startCounter) * ms;
                Scopes.TryGetValue(path, out var v);
                Scopes[path] = (v.self + t - _child[i], v.total + t, v.count + 1);
            }
            _frames++;
        }

        public static string Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"deep_profiler frames={_frames}");
            if (_frames == 0) return sb.ToString();
            foreach (var kv in Scopes.OrderByDescending(x => x.Value.self).Take(70))
                sb.AppendLine(string.Format(Inv, "  self={0,7:F3} total={1,7:F3} calls={2,6:F2} {3}", kv.Value.self / _frames, kv.Value.total / _frames, kv.Value.count / (double)_frames, kv.Key));
            return sb.ToString();
        }
    }
}
