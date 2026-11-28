using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace GeosPerformance
{
    /// <summary>
    /// The main camera's four directional shadow cascades, for drawing each shadow caster only into the cascades its
    /// shadow can fall in. With stable fit, a pixel takes its shadow from the first cascade whose bounding sphere
    /// contains it, so a caster matters to a cascade only when its shadow reaches that sphere.
    /// </summary>
    internal readonly struct Cascades
    {
        public const int Count = 4;

        /// <summary>Bucket for casters whose shadow reaches no cascade.</summary>
        public const int None = Count;

        private static readonly int[] SphereIds =
        {
            Shader.PropertyToID("unity_ShadowSplitSpheres0"), Shader.PropertyToID("unity_ShadowSplitSpheres1"),
            Shader.PropertyToID("unity_ShadowSplitSpheres2"), Shader.PropertyToID("unity_ShadowSplitSpheres3"),
        };

        /// <summary>Last frame's sphere centers along the view axis and radii, as fractions of the shadow distance.</summary>
        private static readonly float[] Along = new float[Count], Radius = new float[Count];

        private static bool _observed, _posed;
        private static Vector3 _lastEye, _lastForward;
        private static float _lastDistance;

        private readonly float _c0x, _c0y, _c0z, _r0, _c1x, _c1y, _c1z, _r1, _c2x, _c2y, _c2z, _r2, _c3x, _c3y, _c3z, _r3;
        private readonly float _lx, _ly, _lz, _ground;

        /// <summary>False when every caster must go to every cascade, such as without sunlight or with a camera this does not model.</summary>
        public readonly bool Valid;

        /// <param name="camera">The main camera.</param>
        /// <param name="light">Direction the sunlight travels in planet space, or zero without shadows.</param>
        /// <param name="groundRadius">Radius of a sphere just under the planet's surface, where shadows end.</param>
        /// <param name="slack">Distance the camera may move before the cascades are used.</param>
        /// <param name="turn">Angle in degrees the camera may turn or widen its field of view before the cascades are used.</param>
        public Cascades(Camera camera, Vector3 light, float groundRadius, float slack, float turn)
        {
            this = default;
            if (light == Vector3.zero || QualitySettings.shadowCascades != Count || QualitySettings.shadowProjection != ShadowProjection.StableFit
                || camera.orthographic || camera.projectionMatrix.m02 != 0f || camera.projectionMatrix.m12 != 0f) return;
            var t = camera.transform;
            Vector3 eye = t.position, fwd = t.forward;
            float fov = camera.fieldOfView, aspect = camera.aspect;
            float distance = Mathf.Min(QualitySettings.shadowDistance, camera.farClipPlane);
            Vector3 split = QualitySettings.shadowCascade4Split;
            float near = camera.nearClipPlane;
            float rad = turn * Mathf.Deg2Rad;
            if (_observed)
            {
                // A wider field of view widens each slice and its sphere.
                float widen = Mathf.Tan(Mathf.Min(fov * 0.5f + turn, 89f) * Mathf.Deg2Rad) / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
                (_c0x, _c0y, _c0z, _r0) = Observed(0, eye, fwd, distance, slack, rad, widen);
                (_c1x, _c1y, _c1z, _r1) = Observed(1, eye, fwd, distance, slack, rad, widen);
                (_c2x, _c2y, _c2z, _r2) = Observed(2, eye, fwd, distance, slack, rad, widen);
                (_c3x, _c3y, _c3z, _r3) = Observed(3, eye, fwd, distance, slack, rad, widen);
            }
            else
            {
                (_c0x, _c0y, _c0z, _r0) = Sphere(eye, fwd, fov, aspect, near, distance * split.x, slack, turn, rad);
                (_c1x, _c1y, _c1z, _r1) = Sphere(eye, fwd, fov, aspect, distance * split.x, distance * split.y, slack, turn, rad);
                (_c2x, _c2y, _c2z, _r2) = Sphere(eye, fwd, fov, aspect, distance * split.y, distance * split.z, slack, turn, rad);
                (_c3x, _c3y, _c3z, _r3) = Sphere(eye, fwd, fov, aspect, distance * split.z, distance, slack, turn, rad);
            }
            (_lx, _ly, _lz) = (light.x, light.y, light.z);
            _ground = groundRadius;
            Valid = true;
        }

        /// <summary>
        /// Records the spheres Unity used for the main camera's last frame, relative to that frame's camera, so the next
        /// cascades can follow them; call when the main camera starts rendering, before it draws this frame's shadows.
        /// </summary>
        public static void Observe(Camera camera)
        {
            var t = camera.transform;
            float distance = Mathf.Min(QualitySettings.shadowDistance, camera.farClipPlane);
            if (_posed)
            {
                _observed = true;
                for (int k = 0; k < Count && _observed; k++)
                {
                    Vector4 v = Shader.GetGlobalVector(SphereIds[k]);
                    var offset = new Vector3(v.x, v.y, v.z) - _lastEye;
                    float along = Vector3.Dot(offset, _lastForward);
                    // Unity centers each sphere on the view axis; anything else came from another camera or no shadows.
                    _observed = v.w > 0f && (offset - _lastForward * along).sqrMagnitude < 0.01f;
                    Along[k] = along / _lastDistance;
                    Radius[k] = Mathf.Sqrt(v.w) / _lastDistance;
                }
            }
            (_lastEye, _lastForward, _lastDistance, _posed) = (t.position, t.forward, distance, true);
        }

        /// <summary>Last frame's sphere for a cascade, scaled to this shadow distance and grown by how far moving, turning and widening the view can carry it.</summary>
        private static (float, float, float, float) Observed(int k, Vector3 eye, Vector3 fwd, float distance, float slack, float rad, float widen)
        {
            float z = Along[k] * distance, r = Radius[k] * distance * widen;
            r = r * 1.02f + 0.5f + slack + (z + r) * rad;
            Vector3 c = eye + fwd * z;
            return (c.x, c.y, c.z, r);
        }

        /// <summary>
        /// A sphere around Unity's cascade sphere for the frustum slice between two view depths, for any camera
        /// within the slack and turn of this one: it encloses the slice's spheres at this field of view and at the
        /// widest allowed one, then grows by how far turning and moving can carry them, plus room for differences
        /// from Unity's own fit.
        /// </summary>
        private static (float, float, float, float) Sphere(Vector3 eye, Vector3 fwd, float fov, float aspect, float near, float far, float slack, float turn, float rad)
        {
            var (z0, r0) = SliceSphere(fov, aspect, near, far);
            var (z1, r1) = SliceSphere(Mathf.Min(fov + 2f * turn, 170f), aspect, near, far);
            float z = (z0 + z1) * 0.5f;
            float r = Mathf.Abs(z1 - z0) * 0.5f + Mathf.Max(r0, r1);
            // Unity fits its spheres somewhat differently, so this only stands in until its spheres can be read back.
            r = r * 1.5f + 5f + slack + (z + r) * rad;
            Vector3 c = eye + fwd * z;
            return (c.x, c.y, c.z, r);
        }

        /// <summary>The smallest sphere centered on the view axis around the frustum slice between two view depths, as distance along the axis and radius.</summary>
        private static (float, float) SliceSphere(float fov, float aspect, float near, float far)
        {
            float tanV = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad), tanH = tanV * aspect;
            float k = tanV * tanV + tanH * tanH;
            float z = Mathf.Min((far + near) * (1f + k) * 0.5f, far);
            float r2 = Mathf.Max(near * near * k + (z - near) * (z - near), far * far * k + (far - z) * (far - z));
            return (z, Mathf.Sqrt(r2));
        }

        /// <summary>The nearest cascade whose sphere a caster's shadow can reach, or <see cref="None"/>.</summary>
        /// <param name="x">Position of the caster's base in planet space.</param>
        /// <param name="y">Position of the caster's base in planet space.</param>
        /// <param name="z">Position of the caster's base in planet space.</param>
        /// <param name="height">How far the caster rises above its base.</param>
        /// <param name="radius">How far the caster extends sideways from its base.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int First(float x, float y, float z, float height, float radius)
        {
            if (!Valid) return 0;
            float half = height * 0.5f;
            float s = half > 0f ? half / Mathf.Sqrt(x * x + y * y + z * z) : 0f;
            // Every point of the caster's shadow lies within half its height of the shadow cast from its middle, which
            // runs no longer than the shadow from its top.
            float mx = x + x * s, my = y + y * s, mz = z + z * s;
            float tx = mx + x * s, ty = my + y * s, tz = mz + z * s;
            float along = tx * _lx + ty * _ly + tz * _lz;
            float length = 0f;
            // Light from below the horizon casts no shadow, so the caster only matters where it stands. The ray from the
            // top meets the ground no later than c / -along.
            float c = tx * tx + ty * ty + tz * tz - _ground * _ground;
            if (along < 0f && c > 0f) length = Mathf.Min(c / -along, View.MaxShadowLength);
            float extent = radius + half;
            if (Reaches(_c0x, _c0y, _c0z, _r0 + extent, mx, my, mz, length)) return 0;
            if (Reaches(_c1x, _c1y, _c1z, _r1 + extent, mx, my, mz, length)) return 1;
            if (Reaches(_c2x, _c2y, _c2z, _r2 + extent, mx, my, mz, length)) return 2;
            if (Reaches(_c3x, _c3y, _c3z, _r3 + extent, mx, my, mz, length)) return 3;
            return None;
        }

        /// <summary>Whether the light ray from a point, up to a length, passes within a radius of a sphere's center.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Reaches(float cx, float cy, float cz, float r, float x, float y, float z, float length)
        {
            float vx = cx - x, vy = cy - y, vz = cz - z;
            float t = vx * _lx + vy * _ly + vz * _lz;
            if (t < 0f) t = 0f;
            else if (t > length) t = length;
            vx -= _lx * t;
            vy -= _ly * t;
            vz -= _lz * t;
            return vx * vx + vy * vy + vz * vz <= r * r;
        }
    }

    /// <summary>
    /// A draw's instance count for each cascade, kept in counters the GPU copies into the draw's arguments. The
    /// draw's instances are ordered by nearest cascade, so each cascade draws a prefix of them.
    /// </summary>
    internal sealed class CascadeCounts
    {
        /// <summary>Counters holding each cascade's instance count, then the full count.</summary>
        public readonly ComputeBuffer[] Counters = new ComputeBuffer[Cascades.Count + 1];
        private readonly int[] _set = new int[Cascades.Count + 1];

        /// <summary>Instances drawn in each cascade, then in total.</summary>
        public readonly int[] Prefix = new int[Cascades.Count + 1];

        public CascadeCounts()
        {
            for (int k = 0; k <= Cascades.Count; k++)
            {
                Counters[k] = new ComputeBuffer(1, 4, ComputeBufferType.Append);
                Counters[k].SetCounterValue(0);
            }
        }

        /// <summary>Sets the counters from <see cref="Prefix"/>.</summary>
        public void Upload()
        {
            for (int k = 0; k <= Cascades.Count; k++)
            {
                if (_set[k] == Prefix[k]) continue;
                Counters[k].SetCounterValue((uint)Prefix[k]);
                _set[k] = Prefix[k];
            }
        }

        public void Release()
        {
            foreach (var c in Counters) c.Release();
        }
    }

    /// <summary>Copies per-cascade instance counts into draw arguments around the main camera's shadow cascades.</summary>
    internal static class ShadowCounts
    {
        public static bool Enabled = true;

        private static readonly CommandBuffer[] Before = new CommandBuffer[Cascades.Count];
        private static readonly CommandBuffer After = new() { name = "GeosPerformance shadow counts restore" };
        private static readonly List<(ComputeBuffer args, int offset, CascadeCounts counts)> Sites = new();
        private static Light? _attached;

        static ShadowCounts()
        {
            for (int k = 0; k < Cascades.Count; k++) Before[k] = new CommandBuffer { name = $"GeosPerformance shadow counts {k}" };
        }

        /// <summary>Has the main camera's next shadow cascades draw only each cascade's prefix of a draw's instances.</summary>
        /// <param name="args">The draw's indirect arguments.</param>
        /// <param name="offset">Byte offset of the instance count in <paramref name="args"/>.</param>
        /// <param name="counts">The draw's per-cascade counts, already uploaded.</param>
        public static void Add(ComputeBuffer args, int offset, CascadeCounts counts)
        {
            if (!Enabled || counts.Prefix[0] == counts.Prefix[Cascades.Count]) return;
            Sites.Add((args, offset, counts));
        }

        public static void OnPreCull(Camera cam)
        {
            if (cam != GameCamera.main) return;
            Cascades.Observe(cam);
            foreach (var b in Before) b.Clear();
            After.Clear();
            foreach (var (args, offset, counts) in Sites)
            {
                int current = counts.Prefix[Cascades.Count];
                for (int k = 0; k < Cascades.Count; k++)
                {
                    if (counts.Prefix[k] == current) continue;
                    Before[k].CopyCounterValue(counts.Counters[k], args, (uint)offset);
                    current = counts.Prefix[k];
                }
                After.CopyCounterValue(counts.Counters[Cascades.Count], args, (uint)offset);
            }
            Sites.Clear();
            Attach(GameMain.universeSimulator?.LocalStarSimulator()?.sunLight);
        }

        /// <summary>Takes the commands off the light so other cameras' shadows never run them.</summary>
        public static void OnPostRender(Camera cam)
        {
            if (cam == GameCamera.main) Detach();
        }

        private static void Attach(Light? sun)
        {
            if (_attached == sun) return;
            Detach();
            if (sun == null) return;
            for (int k = 0; k < Cascades.Count; k++) sun.AddCommandBuffer(LightEvent.BeforeShadowMapPass, Before[k], (ShadowMapPass)((int)ShadowMapPass.DirectionalCascade0 << k));
            sun.AddCommandBuffer(LightEvent.AfterShadowMapPass, After, ShadowMapPass.DirectionalCascade3);
            _attached = sun;
        }

        public static void Detach()
        {
            if (_attached == null) return;
            foreach (var b in Before) _attached.RemoveCommandBuffer(LightEvent.BeforeShadowMapPass, b);
            _attached.RemoveCommandBuffer(LightEvent.AfterShadowMapPass, After);
            _attached = null;
        }
    }
}
