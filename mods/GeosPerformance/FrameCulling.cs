using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GeosPerformance
{
    /// <summary>Something drawn with every instance on the planet that can draw only the instances in view instead.</summary>
    internal interface ICullTarget
    {
        /// <summary>The last frame the game drew this target through the mod.</summary>
        int LastDrawn { get; }

        /// <summary>False once the game has freed the target.</summary>
        bool Alive { get; }

        /// <summary>Snapshots the game data to cull on the main thread and returns how many chunks to split it into.</summary>
        /// <param name="view">View to cull against.</param>
        int Prepare(View view);

        /// <summary>Culls one chunk; runs on a worker thread.</summary>
        void Run(int chunk);

        /// <summary>Uploads the visible instances to the GPU on the main thread.</summary>
        void Upload();

        int Visible { get; }

        int Total { get; }
    }

    /// <summary>
    /// Culls each frame's instances on worker threads between the game's simulation step (which runs before
    /// Update) and rendering, using the previous frame's camera widened by how far the camera moved since.
    /// </summary>
    internal static class FrameCulling
    {
        private static readonly List<ICullTarget> Targets = new();
        private static readonly List<ICullTarget> Job = new();
        private static readonly List<ICullTarget> Late = new();
        private static int[] _starts = new int[16];
        private static int _jobFrame = -1;
        private static bool _haveView;
        private static View _next;
        private static bool _prevValid;
        private static Quaternion _baseRot;
        private static Vector3 _baseEye;
        private static float _baseFov, _baseAspect, _widen, _slack;
        private static ManualLogSource _log = null!;

        public static readonly Stats Stats = new();

        public static void Install(ManualLogSource log)
        {
            _log = log;
            Camera.onPreCull += OnPreCull;
            // After OnPreCull, which uploads this frame's counts.
            Camera.onPreCull += ShadowCounts.OnPreCull;
            Camera.onPostRender += ShadowCounts.OnPostRender;
        }

        public static void Uninstall()
        {
            Camera.onPreCull -= OnPreCull;
            Camera.onPreCull -= ShadowCounts.OnPreCull;
            Camera.onPostRender -= ShadowCounts.OnPostRender;
            ShadowCounts.Detach();
            Workers.Stop();
            Targets.Clear();
            Job.Clear();
            Late.Clear();
            _haveView = _prevValid = false;
        }

        public static void Register(ICullTarget target)
        {
            if (!Targets.Contains(target)) Targets.Add(target);
        }

        /// <summary>Starts culling for this frame; call from Update, after this frame's simulation steps and other scripts' Updates.</summary>
        public static void BeginFrame()
        {
            if (!_haveView) return;
            long start = Stopwatch.GetTimestamp();
            // A job whose frame never rendered may still be running.
            Workers.Wait(Workers.Frame);
            for (int i = Targets.Count - 1; i >= 0; i--)
            {
                var t = Targets[i];
                if (!t.Alive || t.LastDrawn < Time.frameCount - 2) Targets.RemoveAt(i);
            }
            if (Launch(Targets, _next)) _jobFrame = Time.frameCount;
            Stats.Main(start);
        }

        /// <summary>Waits for jobs whose frame never rendered before the simulation changes the arrays they read.</summary>
        [HarmonyPatch(typeof(GameMain), nameof(GameMain.FixedUpdate))]
        [HarmonyPrefix]
        private static void BeforeSimulation()
        {
            Workers.Wait(Workers.Frame);
            Workers.Wait(Workers.Entities);
        }

        /// <summary>Prepares the targets against a view and starts culling them on the workers.</summary>
        private static bool Launch(List<ICullTarget> targets, View view)
        {
            Job.Clear();
            int total = 0;
            foreach (var t in targets)
            {
                int chunks = t.Prepare(view);
                if (chunks == 0) continue;
                if (_starts.Length <= Job.Count) System.Array.Resize(ref _starts, Job.Count * 2);
                _starts[Job.Count] = total;
                Job.Add(t);
                total += chunks;
            }
            if (total == 0) return false;
            Workers.Begin(Workers.Frame, total, RunChunk);
            return true;
        }

        private static readonly System.Action<int> RunChunk = chunk =>
        {
            int t = Job.Count - 1;
            while (_starts[t] > chunk) t--;
            Job[t].Run(chunk - _starts[t]);
        };

        private static void OnPreCull(Camera cam)
        {
            if (cam != GameCamera.main || GameMain.localPlanet == null || Targets.Count == 0) return;
            long start = Stopwatch.GetTimestamp();
            bool fromJob = _jobFrame == Time.frameCount;
            if (fromJob)
            {
                Workers.Wait(Workers.Frame);
                Stats.Wait(start);
                if (!Covers(cam))
                {
                    fromJob = false;
                    Stats.Miss();
                }
            }
            float radius = GameMain.localPlanet.realRadius;
            // Targets first drawn this frame, or every target when the camera moved past the prediction, are culled now against the current camera.
            Late.Clear();
            foreach (var t in Targets)
                if (!fromJob || !Job.Contains(t)) Late.Add(t);
            if (Late.Count > 0)
            {
                var light = LightDirection();
                var now = new View(cam.projectionMatrix * cam.worldToCameraMatrix, cam.transform.position, radius, 0f, light, new Cascades(cam, light, radius - 5f, 0f, 0f));
                if (Launch(Late, now)) Workers.Wait(Workers.Frame);
            }
            if (Workers.Frame.Error != null)
            {
                _log.LogError($"Culling failed and is now off: {Workers.Frame.Error}");
                Workers.Frame.Error = null;
                Plugin.DisableCulling();
                return;
            }
            int visible = 0, total = 0;
            foreach (var t in Targets)
            {
                t.Upload();
                visible += t.Visible;
                total += t.Total;
            }
            _next = Predict(cam, radius);
            _haveView = true;
            Stats.Main(start);
            Stats.Frame(visible, total);
        }

        /// <summary>Whether the predicted view still contains everything the camera can see now.</summary>
        private static bool Covers(Camera cam)
        {
            var transform = cam.transform;
            float turn = Quaternion.Angle(_baseRot, transform.rotation) + Mathf.Abs(cam.fieldOfView - _baseFov);
            return turn <= _widen && (transform.position - _baseEye).magnitude <= _slack && Mathf.Approximately(cam.aspect, _baseAspect)
                // Blueprint mode shifts the projection sideways, and a turn then moves the edges unevenly.
                && cam.projectionMatrix.m02 == 0f;
        }

        /// <summary>The view for the next frame: this frame's view widened by 1.5 times the camera's last turn and move, plus a little for a turn starting from rest.</summary>
        private static View Predict(Camera cam, float radius)
        {
            var transform = cam.transform;
            Quaternion rot = transform.rotation;
            Vector3 eye = transform.position;
            float fov = cam.fieldOfView;
            float turn = _prevValid ? Quaternion.Angle(_baseRot, rot) + Mathf.Abs(fov - _baseFov) : 0f;
            float move = _prevValid ? (eye - _baseEye).magnitude : 0f;
            _widen = turn * 1.5f + 2f;
            _slack = move * 1.5f + 1f;
            (_baseRot, _baseEye, _baseFov, _baseAspect, _prevValid) = (rot, eye, fov, cam.aspect, true);

            float baseH = Mathf.Atan(Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) * cam.aspect) * Mathf.Rad2Deg;
            // A projection cannot widen past 90°, so Covers accepts only the widening actually applied.
            _widen = Mathf.Min(_widen, 89f - fov * 0.5f, 89f - baseH);
            float halfV = fov * 0.5f + _widen;
            float halfH = baseH + _widen;
            float aspect = Mathf.Tan(halfH * Mathf.Deg2Rad) / Mathf.Tan(halfV * Mathf.Deg2Rad);
            var projection = Matrix4x4.Perspective(halfV * 2f, aspect, cam.nearClipPlane, cam.farClipPlane);
            var light = LightDirection();
            return new View(projection * cam.worldToCameraMatrix, eye, radius, _slack, light, new Cascades(cam, light, radius - 5f, _slack, _widen));
        }

        internal static Vector3 LightDirection()
        {
            var sun = GameMain.universeSimulator?.LocalStarSimulator()?.sunLight;
            return sun != null && sun.isActiveAndEnabled && sun.shadows != LightShadows.None && QualitySettings.shadows != ShadowQuality.Disable
                ? sun.transform.forward
                : Vector3.zero;
        }
    }

    /// <summary>Main-thread cost and visible share of culling per frame, read by the benchmark plugin.</summary>
    internal sealed class Stats
    {
        private long _mainTicks, _waitTicks, _frames, _misses, _visible, _total;

        public void Miss() => _misses++;

        public void Main(long start) => _mainTicks += Stopwatch.GetTimestamp() - start;

        public void Wait(long start) => _waitTicks += Stopwatch.GetTimestamp() - start;

        public void Frame(int visible, int total)
        {
            _frames++;
            _visible += visible;
            _total += total;
        }

        public void Reset() => _mainTicks = _waitTicks = _frames = _misses = _visible = _total = 0;

        public override string ToString() => _frames == 0
            ? "culling none"
            : $"culling main_ms={_mainTicks * 1000.0 / Stopwatch.Frequency / _frames:F3} wait_ms={_waitTicks * 1000.0 / Stopwatch.Frequency / _frames:F3} visible={_visible / _frames} total={_total / _frames} recull={_misses * 100.0 / _frames:F1}%";
    }
}
