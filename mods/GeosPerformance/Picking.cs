using HarmonyLib;
using UnityEngine;

namespace GeosPerformance
{
    /// <summary>
    /// Rejects box raycasts whose ray misses the box's bounding sphere before the exact test. Mouse picking tests
    /// every collider in the physics blocks under the cursor each tick, thousands in a dense factory, and almost all miss.
    /// </summary>
    internal static class Picking
    {
        public static bool Enabled = true;

        [HarmonyPatch(typeof(Phys), nameof(Phys.RayCastOBB))]
        [HarmonyPrefix]
        private static bool RayCastOBB(Vector3 origin, Vector3 dir, float length, Vector3 extents, Vector3 center, out RCHCPU rch, ref bool __result)
        {
            rch = default;
            if (!Enabled) return true;
            Vector3 d = dir, toCenter = center - origin;
            float dd = d.sqrMagnitude;
            if (dd <= 0f) return true;
            // The exact test follows origin + dir * t for t in [0, length].
            float t = Mathf.Clamp(Vector3.Dot(toCenter, d) / dd, 0f, length);
            if ((toCenter - d * t).sqrMagnitude <= Vector3.Dot(extents, extents) * 1.001f + 1e-4f) return true;
            __result = false;
            return false;
        }
    }
}
