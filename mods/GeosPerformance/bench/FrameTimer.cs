using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace GeosPerfBench
{
    /// <summary>Splits the main thread's frame into phases with timestamps around Update, LateUpdate, each camera and the end of the frame.</summary>
    internal static class FrameTimer
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly double TickMs = 1000.0 / Stopwatch.Frequency;
        private static readonly Dictionary<string, double> Totals = new();
        private static readonly Dictionary<(string, string), string> Keys = new();
        private static readonly List<(string what, long at)> Marks = new();
        private static int _frames;
        public static bool Active;

        public static void Mark(string what)
        {
            if (Active) Marks.Add((what, Stopwatch.GetTimestamp()));
        }

        /// <summary>Called at the start of a frame; adds the gaps between the previous frame's marks.</summary>
        public static void NextFrame()
        {
            long now = Stopwatch.GetTimestamp();
            if (Active && Marks.Count > 0)
            {
                Marks.Add(("next frame", now));
                for (int i = 1; i < Marks.Count; i++)
                {
                    var pair = (Marks[i - 1].what, Marks[i].what);
                    if (!Keys.TryGetValue(pair, out var key)) Keys[pair] = key = $"{pair.Item1} -> {pair.Item2}";
                    Totals.TryGetValue(key, out var v);
                    Totals[key] = v + (Marks[i].at - Marks[i - 1].at) * TickMs;
                }
                _frames++;
            }
            Marks.Clear();
            Mark("frame start");
        }

        public static void Reset()
        {
            Totals.Clear();
            Marks.Clear();
            _frames = 0;
        }

        public static string Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"frames={_frames}");
            if (_frames == 0) return sb.ToString();
            double sum = Totals.Values.Sum() / _frames;
            sb.AppendLine(string.Format(Inv, "total_ms={0:F3}", sum));
            foreach (var kv in Totals.OrderByDescending(x => x.Value))
                sb.AppendLine(string.Format(Inv, "{0,8:F3} ms  {1}", kv.Value / _frames, kv.Key));
            return sb.ToString();
        }

        private static readonly Dictionary<Camera, string[]> Names = new();

        private static string Name(Camera c, int phase)
        {
            if (!Names.TryGetValue(c, out var n)) Names[c] = n = new[] { $"{c.name} precull", $"{c.name} prerender", $"{c.name} postrender" };
            return n[phase];
        }

        public static void Install(GameObject host)
        {
            host.AddComponent<Early>();
            host.AddComponent<Late>();
            Camera.onPreCull += c => Mark(Name(c, 0));
            Camera.onPreRender += c => Mark(Name(c, 1));
            Camera.onPostRender += c => Mark(Name(c, 2));
        }

        [DefaultExecutionOrder(-32000)]
        private sealed class Early : MonoBehaviour
        {
            private void Start() => StartCoroutine(EndOfFrame());

            private void FixedUpdate() => Mark("fixed start");

            private void Update() => NextFrame();

            private void LateUpdate() => Mark("lateupdate start");

            private static IEnumerator EndOfFrame()
            {
                var wait = new WaitForEndOfFrame();
                while (true)
                {
                    yield return wait;
                    Mark("end of frame");
                }
            }
        }

        [DefaultExecutionOrder(32000)]
        private sealed class Late : MonoBehaviour
        {
            private void FixedUpdate() => Mark("fixed end");

            private void Update() => Mark("update end");

            private void LateUpdate() => Mark("lateupdate end");
        }
    }
}
