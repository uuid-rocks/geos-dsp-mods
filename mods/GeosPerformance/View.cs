using System.Runtime.CompilerServices;
using UnityEngine;

namespace GeosPerformance
{
    /// <summary>A camera's view of the local planet, for culling points in planet space off the main thread.</summary>
    internal readonly struct View
    {
        /// <summary>Points this far outside the view still count as visible, so their shadows can fall into view.</summary>
        private const float FrustumMargin = 4f;

        /// <summary>The horizon test uses a sphere this far below the planet radius, so lowered terrain cannot hide visible points.</summary>
        private const float OccluderInset = 5f;

        private static readonly Plane[] Planes = new Plane[6];

        private readonly float _n0x, _n0y, _n0z, _d0, _n1x, _n1y, _n1z, _d1, _n2x, _n2y, _n2z, _d2, _n3x, _n3y, _n3z, _d3;
        private readonly float _ex, _ey, _ez, _k, _eye2, _occluder;
        private readonly bool _horizon;
        private readonly float _lx, _ly, _lz, _ground;
        private readonly bool _shadows;

        /// <summary>How fast each side plane's distance grows along the light, where positive.</summary>
        private readonly float _q0, _q1, _q2, _q3;

        /// <summary>The camera's shadow cascades for this view.</summary>
        public readonly Cascades Cascades;

        /// <summary>Longest shadow followed when looking for shadows cast into view.</summary>
        internal const float MaxShadowLength = 300f;

        /// <param name="worldToProjection">Projection times world-to-camera matrix whose side planes bound the view.</param>
        /// <param name="eye">Camera position in planet space.</param>
        /// <param name="planetRadius">Radius of the local planet.</param>
        /// <param name="slack">Distance the camera may move before the view is used, widening every test by that much.</param>
        /// <param name="light">Direction the sunlight travels in planet space, or zero when nothing casts shadows.</param>
        /// <param name="cascades">The camera's shadow cascades, widened like the rest of the view.</param>
        public View(Matrix4x4 worldToProjection, Vector3 eye, float planetRadius, float slack, Vector3 light, Cascades cascades)
        {
            Cascades = cascades;
            GeometryUtility.CalculateFrustumPlanes(worldToProjection, Planes);
            float margin = FrustumMargin + slack;
            (_n0x, _n0y, _n0z, _d0) = (Planes[0].normal.x, Planes[0].normal.y, Planes[0].normal.z, Planes[0].distance + margin);
            (_n1x, _n1y, _n1z, _d1) = (Planes[1].normal.x, Planes[1].normal.y, Planes[1].normal.z, Planes[1].distance + margin);
            (_n2x, _n2y, _n2z, _d2) = (Planes[2].normal.x, Planes[2].normal.y, Planes[2].normal.z, Planes[2].distance + margin);
            (_n3x, _n3y, _n3z, _d3) = (Planes[3].normal.x, Planes[3].normal.y, Planes[3].normal.z, Planes[3].distance + margin);
            (_ex, _ey, _ez) = (eye.x, eye.y, eye.z);
            float occluder = Mathf.Max(0f, planetRadius - OccluderInset - slack);
            _eye2 = eye.sqrMagnitude;
            _occluder = occluder;
            _k = _eye2 - occluder * occluder;
            _horizon = _k > 0f;
            (_lx, _ly, _lz) = (light.x, light.y, light.z);
            _shadows = light != Vector3.zero;
            _ground = planetRadius - OccluderInset;
            _q0 = Mathf.Max(0f, _n0x * _lx + _n0y * _ly + _n0z * _lz);
            _q1 = Mathf.Max(0f, _n1x * _lx + _n1y * _ly + _n1z * _lz);
            _q2 = Mathf.Max(0f, _n2x * _lx + _n2y * _ly + _n2z * _lz);
            _q3 = Mathf.Max(0f, _n3x * _lx + _n3y * _ly + _n3z * _lz);
        }

        /// <summary>Whether a point is inside the side planes of the view and above the planet's horizon.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Contains(float x, float y, float z)
        {
            if (_n0x * x + _n0y * y + _n0z * z + _d0 < 0f) return false;
            if (_n1x * x + _n1y * y + _n1z * z + _d1 < 0f) return false;
            if (_n2x * x + _n2y * y + _n2z * z + _d2 < 0f) return false;
            if (_n3x * x + _n3y * y + _n3z * z + _d3 < 0f) return false;
            return !BehindHorizon(x, y, z);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool BehindHorizon(float x, float y, float z) => BehindHorizon(x, y, z, _k);

        /// <param name="k">Squared distance from the eye to the occluder's horizon, shrunk for a sphere's radius.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool BehindHorizon(float x, float y, float z, float k)
        {
            if (!_horizon || k <= 0f) return false;
            // t is how far the point lies past the eye toward the planet center; the point is hidden when it is
            // beyond the horizon plane and inside the sphere's shadow cone.
            float vx = x - _ex, vy = y - _ey, vz = z - _ez;
            float t = -(vx * _ex + vy * _ey + vz * _ez);
            return t > k && t * t > k * (vx * vx + vy * vy + vz * vz);
        }

        /// <summary>Whether a point, or a sphere around it, or the shadow either casts toward the ground may be visible.</summary>
        /// <param name="radius">Radius of the sphere around the point; 0 for a point.</param>
        /// <param name="top2">Squared distance from the planet's center to the top of the sphere, when the caller has it.</param>
        public bool ContainsOrShadows(float x, float y, float z, float radius = 0f, float top2 = 0f)
        {
            float s0 = _n0x * x + _n0y * y + _n0z * z + _d0 + radius;
            float s1 = _n1x * x + _n1y * y + _n1z * z + _d1 + radius;
            float s2 = _n2x * x + _n2y * y + _n2z * z + _d2 + radius;
            float s3 = _n3x * x + _n3y * y + _n3z * z + _d3 + radius;
            // A sphere is hidden only where a smaller occluder hides its center.
            float k = _k;
            if (radius > 0f)
            {
                float occluder = _occluder - radius;
                k = occluder > 0f ? _eye2 - occluder * occluder : 0f;
            }
            if (s0 >= 0f && s1 >= 0f && s2 >= 0f && s3 >= 0f && !BehindHorizon(x, y, z, k)) return true;
            if (!_shadows) return false;
            // Light from below the horizon casts no shadow here.
            float along = x * _lx + y * _ly + z * _lz;
            if (along >= 0f) return false;
            // The ray from the top of the sphere meets the ground last.
            float r2 = top2;
            if (r2 <= 0f)
            {
                r2 = x * x + y * y + z * z;
                if (radius > 0f)
                {
                    float top = Mathf.Sqrt(r2) + radius;
                    r2 = top * top;
                }
            }
            float c = r2 - _ground * _ground;
            if (c <= 0f) return false;
            // The ray meets the ground no later than c / -along, which needs no square root; most points outside the
            // view cannot reach it even that far.
            float bound = Mathf.Min(c / -along, MaxShadowLength);
            if (s0 + _q0 * bound < 0f || s1 + _q1 * bound < 0f || s2 + _q2 * bound < 0f || s3 + _q3 * bound < 0f) return false;
            // Where the light ray from the point meets the ground sphere, or the longest shadow when it passes the planet.
            float disc = along * along - c;
            float length = disc >= 0f ? Mathf.Min(-along - Mathf.Sqrt(disc), MaxShadowLength) : MaxShadowLength;
            // Clip the light ray from the point to the ground against the side planes; the shadow can show only where the ray stays inside all of them.
            float t0 = 0f, t1 = length;
            if (!Clip(_n0x, _n0y, _n0z, s0, ref t0, ref t1)) return false;
            if (!Clip(_n1x, _n1y, _n1z, s1, ref t0, ref t1)) return false;
            if (!Clip(_n2x, _n2y, _n2z, s2, ref t0, ref t1)) return false;
            if (!Clip(_n3x, _n3y, _n3z, s3, ref t0, ref t1)) return false;
            return !(BehindHorizon(x + _lx * t0, y + _ly * t0, z + _lz * t0, k) && BehindHorizon(x + _lx * t1, y + _ly * t1, z + _lz * t1, k));
        }

        /// <summary>Narrows [t0, t1] along the light ray from a point to the part in front of one plane; false when none is.</summary>
        /// <param name="start">The point's distance in front of the plane.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Clip(float nx, float ny, float nz, float start, ref float t0, ref float t1)
        {
            float rate = nx * _lx + ny * _ly + nz * _lz;
            if (rate == 0f) return start >= 0f;
            float t = -start / rate;
            if (rate > 0f)
            {
                if (t > t0) t0 = t;
            }
            else if (t < t1) t1 = t;
            return t0 <= t1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float DistanceSquared(float x, float y, float z) => (x - _ex) * (x - _ex) + (y - _ey) * (y - _ey) + (z - _ez) * (z - _ez);
    }
}
