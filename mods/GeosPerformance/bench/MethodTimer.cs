using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;

namespace GeosPerfBench
{
    /// <summary>Times chosen methods with Harmony prefixes and postfixes and reports their inclusive time per frame.</summary>
    internal static class MethodTimer
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly Dictionary<MethodBase, (long ticks, long calls)> Totals = new();
        private static readonly Dictionary<MethodBase, int> Depth = new();
        private static int _frames;
        public static bool Active;

        public static void Add(Harmony harmony, string type, string method)
        {
            var t = AccessTools.TypeByName(type) ?? throw new System.ArgumentException($"no type {type}");
            foreach (var m in AccessTools.GetDeclaredMethods(t).Where(m => m.Name == method && !m.IsAbstract))
            {
                harmony.Patch(m, new HarmonyMethod(typeof(MethodTimer), nameof(Before)) { priority = Priority.First }, new HarmonyMethod(typeof(MethodTimer), nameof(After)) { priority = Priority.Last });
                Totals[m] = (0, 0);
            }
        }

        private static void Before(MethodBase __originalMethod, out long __state)
        {
            Depth.TryGetValue(__originalMethod, out int d);
            Depth[__originalMethod] = d + 1;
            __state = d == 0 ? Stopwatch.GetTimestamp() : 0;
        }

        private static void After(MethodBase __originalMethod, long __state)
        {
            int d = Depth[__originalMethod] - 1;
            Depth[__originalMethod] = d;
            if (!Active || __state == 0) return;
            var v = Totals[__originalMethod];
            Totals[__originalMethod] = (v.ticks + Stopwatch.GetTimestamp() - __state, v.calls + 1);
        }

        public static void Frame()
        {
            if (Active) _frames++;
        }

        public static void Reset()
        {
            foreach (var k in Totals.Keys.ToList()) Totals[k] = (0, 0);
            _frames = 0;
        }

        public static string Report()
        {
            if (Totals.Count == 0 || _frames == 0) return "";
            var sb = new StringBuilder();
            sb.AppendLine($"methods frames={_frames}");
            foreach (var kv in Totals.OrderByDescending(x => x.Value.ticks))
                sb.AppendLine(string.Format(Inv, "  {0,7:F3} ms {1,7:F2} calls  {2}.{3}", kv.Value.ticks * 1000.0 / Stopwatch.Frequency / _frames, kv.Value.calls / (double)_frames, kv.Key.DeclaringType?.Name, kv.Key.Name));
            return sb.ToString();
        }
    }
}
