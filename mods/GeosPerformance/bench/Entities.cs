using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace GeosPerfBench
{
    /// <summary>Reports what the game's building renderers drew last frame, and how many of those instances the main camera can see.</summary>
    internal static class Entities
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly AccessTools.FieldRef<BatchRenderer, int> CastShadow = AccessTools.FieldRefAccess<BatchRenderer, int>("castShadow");

        public static string Report()
        {
            var gpui = GameMain.localPlanet.factoryModel.gpuiManager;
            var cam = GameCamera.main;
            var planes = GeometryUtility.CalculateFrustumPlanes(cam);
            Vector3 eye = cam.transform.position, fwd = cam.transform.forward;
            float cullDot = Mathf.Cos(Mathf.Atan(Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad * 0.5f) * cam.aspect * 1.05f));
            float radius = GameMain.localPlanet.realRadius;
            using var count = new ComputeBuffer(1, 4, ComputeBufferType.Raw);
            var read = new uint[1];
            var rows = new List<(double tris, string line)>();
            long totalTris = 0, totalDrawn = 0, totalInst = 0, totalFrustum = 0, totalCone = 0;
            foreach (var r in gpui.objectRenderers)
            {
                if (r == null || r.instCursor <= 1 || r.lodBatches == null) continue;
                int inst = 0, cone = 0, frustum = 0;
                for (int i = 1; i < r.instCursor; i++)
                {
                    var o = r.instPool[i];
                    if (o.objId == 0) continue;
                    inst++;
                    var p = new Vector3(o.posx, o.posy, o.posz);
                    var d = p - eye;
                    if (Vector3.Dot(d.normalized, fwd) > cullDot) cone++;
                    bool inside = true;
                    foreach (var pl in planes)
                        if (pl.GetDistanceToPoint(p) < -r.objectDesc.cullingHeight - 2f)
                        {
                            inside = false;
                            break;
                        }
                    float k = eye.sqrMagnitude - (radius - 5f) * (radius - 5f);
                    float t = -Vector3.Dot(d, eye);
                    if (inside && k > 0f && t > k && t * t > k * d.sqrMagnitude) inside = false;
                    if (inside) frustum++;
                }
                var sb = new StringBuilder();
                double tris = 0;
                int drawn = 0;
                for (int l = 0; l < r.lodBatches.Length; l++)
                {
                    var b = r.lodBatches[l];
                    if (b?.idBuffer == null) continue;
                    ComputeBuffer.CopyCount(b.idBuffer, count, 0);
                    count.GetData(read);
                    long idx = 0;
                    for (int s = 0; s < b.mesh.subMeshCount; s++) idx += b.mesh.GetIndexCount(s);
                    tris += read[0] * idx / 3.0;
                    drawn += (int)read[0];
                    sb.Append(string.Format(Inv, " lod{0}={1}x{2}tri d{3:F0} shadow{4}", l, read[0], idx / 3, r.objectDesc.lodDistances[l], CastShadow(b)));
                }
                totalTris += (long)tris;
                totalDrawn += drawn;
                totalInst += inst;
                totalFrustum += frustum;
                totalCone += cone;
                rows.Add((tris, string.Format(Inv, "{0,-28} type={1} inst={2} cone={3} frustum={4} drawn={5} ktris={6:F0} h={7:F1}{8}",
                    r.modelProto?.name ?? r.modelId.ToString(), r.GetType().Name, inst, cone, frustum, drawn, tris / 1000, r.objectDesc.cullingHeight, sb)));
            }
            rows.Sort((a, b) => b.tris.CompareTo(a.tris));
            var o2 = new StringBuilder();
            o2.AppendLine(string.Format(Inv, "total inst={0} cone={1} frustum={2} drawn={3} mtris={4:F2} fov={5:F1} aspect={6:F2}", totalInst, totalCone, totalFrustum, totalDrawn, totalTris / 1e6, cam.fieldOfView, cam.aspect));
            foreach (var row in rows) o2.AppendLine(row.line);
            return o2.ToString();
        }

        private static readonly Dictionary<string, Dictionary<string, uint[]>> Snaps = new();

        /// <summary>Reads back every building batch's instance list as drawn last frame.</summary>
        public static void Snap(string name)
        {
            var snap = new Dictionary<string, uint[]>();
            using var count = new ComputeBuffer(1, 4, ComputeBufferType.Raw);
            var read = new uint[1];
            var gpui = GameMain.localPlanet.factoryModel.gpuiManager;
            void Take(ObjectRenderer?[] renderers, string kind)
            {
                foreach (var r in renderers)
                {
                    if (r?.lodBatches == null || r.instCursor <= 1) continue;
                    foreach (var b in r.lodBatches)
                    {
                        ComputeBuffer.CopyCount(b.idBuffer, count, 0);
                        count.GetData(read);
                        var ids = new uint[Math.Min(read[0], (uint)b.idBuffer.count)];
                        if (ids.Length > 0) b.idBuffer.GetData(ids, 0, 0, ids.Length);
                        Array.Sort(ids);
                        snap[$"{kind}{r.modelId}/lod{b.lod}"] = ids;
                    }
                }
            }
            Take(gpui.objectRenderers, "m");
            Take(gpui.prebuildRenderers, "p");
            Snaps[name] = snap;
        }

        public static string Compare(string a, string b)
        {
            var sb = new StringBuilder();
            int same = 0, diff = 0;
            long total = 0, missing = 0, extra = 0;
            foreach (var kv in Snaps[a])
            {
                var x = kv.Value;
                var y = Snaps[b].TryGetValue(kv.Key, out var v) ? v : new uint[0];
                var sx = new HashSet<uint>(x);
                var sy = new HashSet<uint>(y);
                total += x.Length;
                int m = x.Count(i => !sy.Contains(i)), e = y.Count(i => !sx.Contains(i));
                missing += m;
                extra += e;
                if (m == 0 && e == 0) same++;
                else
                {
                    diff++;
                    sb.AppendLine($"  {kv.Key}: {a}={x.Length} {b}={y.Length} only_{a}={m} only_{b}={e}");
                }
            }
            return $"compare {a} {b}: batches same={same} differ={diff} instances={total} only_{a}={missing} only_{b}={extra}\n" + sb;
        }

        public static string Sizes()
        {
            var sb = new StringBuilder();
            foreach (var r in GameMain.localPlanet.factoryModel.gpuiManager.objectRenderers)
            {
                if (r?.lodBatches == null || r.instCursor <= 1) continue;
                var d = r.objectDesc;
                sb.Append($"m{r.modelId} {r.modelProto?.name} {r.GetType().Name} cullH={d.cullingHeight:F1} verta={d.lodVertas?[0] != null}");
                for (int l = 0; l < d.lodCount; l++) sb.Append($" lod{l} b={d.lodMeshes[l].bounds.center.ToString("F1")}/{d.lodMeshes[l].bounds.extents.ToString("F1")}");
                if (d.colliders != null) foreach (var c in d.colliders) sb.Append($" col={c.pos.ToString("F1")}/{c.ext.ToString("F1")}");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        /// <summary>Sets how many submeshes of every building LOD cast shadows.</summary>
        public static void SetShadows(int submeshes)
        {
            foreach (var r in GameMain.localPlanet.factoryModel.gpuiManager.objectRenderers)
            {
                if (r?.lodBatches == null) continue;
                foreach (var b in r.lodBatches)
                    if (b != null) CastShadow(b) = submeshes;
            }
        }
    }
}
