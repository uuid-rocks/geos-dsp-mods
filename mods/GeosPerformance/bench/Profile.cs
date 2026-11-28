using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine.Profiling;

namespace GeosPerfBench
{
    /// <summary>Averages the CPU and GPU time of every Unity profiler sampler over a number of frames.</summary>
    internal sealed class Profile
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly string _path;
        private readonly int _frames;
        private readonly List<(string name, Recorder rec, double cpu, double gpu, long calls)> _rows = new();
        private int _seen;

        public Profile(string path, int frames, string filter)
        {
            _path = path;
            _frames = frames;
            var names = new List<string>();
            Sampler.GetNames(names);
            foreach (var n in names.Distinct())
            {
                if (filter != "*" && !n.Contains(filter)) continue;
                var r = Recorder.Get(n);
                if (!r.isValid) continue;
                r.enabled = true;
                _rows.Add((n, r, 0, 0, 0));
            }
        }

        /// <summary>Adds the last frame's times; true when done and written.</summary>
        public bool Frame()
        {
            if (++_seen <= 3) return false;
            for (int i = 0; i < _rows.Count; i++)
            {
                var (n, r, cpu, gpu, calls) = _rows[i];
                _rows[i] = (n, r, cpu + r.elapsedNanoseconds, gpu + r.gpuElapsedNanoseconds, calls + r.sampleBlockCount);
            }
            if (_seen < _frames + 3) return false;
            int f = _frames;
            var sb = new StringBuilder();
            sb.AppendLine($"frames={f} samplers={_rows.Count} gpuRecorder={SystemInfo()}");
            foreach (var row in _rows.OrderByDescending(x => x.gpu).ThenByDescending(x => x.cpu))
            {
                row.rec.enabled = false;
                if (row.cpu == 0 && row.gpu == 0) continue;
                sb.AppendLine(string.Format(Inv, "gpu_ms={0,7:F3} cpu_ms={1,7:F3} calls={2,6:F1} {3}", row.gpu / f / 1e6, row.cpu / f / 1e6, row.calls / (double)f, row.name));
            }
            File.WriteAllText(_path, sb.ToString());
            return true;
        }

        private static string SystemInfo() => UnityEngine.SystemInfo.supportsGpuRecorder.ToString();
    }
}
