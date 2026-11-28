using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace GeosPerformance
{
    /// <summary>
    /// Culls buildings, vegetation and veins on the worker threads instead of with the game's LOD culling compute
    /// shader, using the same tests, so the main thread knows which LOD batches are empty and skips their draws.
    /// The game submits every batch of every model in the camera, depth and shadow passes even when it draws nothing.
    /// </summary>
    internal static class EntityCulling
    {
        public static bool Enabled = true;

        private const int ChunkSize = 1024;
        private const int MaxLods = 4;

        private static readonly int LodMulId = Shader.PropertyToID("_Global_LOD_Culling_Mul");
        private static readonly ConditionalWeakTable<ObjectRenderer, Target> Targets = new();
        private static readonly List<Target> Job = new();
        private static readonly List<(Target target, int start, int end, int chunk)> Chunks = new();
        private static Vector3 _eye, _fwd;
        private static float _cullDot, _radius, _lodMul;
        private static Cascades _cascades;
        private static Target? _current;
        private static int _launched = -1;
        private static GPUInstancingManager? _launchedFor;
        private static Vector3 _lastEye;
        private static Quaternion _lastRot;
        private static float _lastFov;
        private static bool _posed;

        /// <summary>One renderer's instances in view for this frame, split by LOD.</summary>
        private sealed class Target
        {
            public ObjectRenderer Renderer = null!;
            public float CullingRadius;
            public int Frame = -1;
            public int FirstChunk, ChunkCount;

            /// <summary>Instance indices per LOD; each chunk writes its own from its first instance index on.</summary>
            public readonly uint[][] Lists = new uint[MaxLods][];

            /// <summary>How many indices each chunk wrote per LOD, at chunk * MaxLods + lod.</summary>
            public int[] ChunkCounts = new int[MaxLods];

            public readonly int[] Counts = new int[MaxLods];

            /// <summary>Whether no instance of the LOD casts a shadow into any cascade this frame.</summary>
            public readonly bool[] Shadowless = new bool[MaxLods];

            /// <summary>Whether this frame orders each LOD's instances by nearest shadow cascade.</summary>
            public bool Shadows;

            public float Height, Radius;
            public bool Measured;

            /// <summary>Each listed instance's nearest shadow cascade, beside it in <see cref="Lists"/>.</summary>
            public readonly byte[][] Cascade = new byte[MaxLods][];

            /// <summary>Each LOD's instances in upload order.</summary>
            public readonly uint[][] Merged = new uint[MaxLods][];

            public readonly CascadeCounts?[] CascadeCounts = new CascadeCounts?[MaxLods];
        }

        private static readonly int[] Bucket = new int[Cascades.Count + 1];

        public static void Patch(Harmony harmony)
        {
            harmony.PatchAll(typeof(EntityCulling));
            harmony.CreateClassProcessor(typeof(RenderPatch)).Patch();
        }

        /// <summary>
        /// Starts culling for this frame; call from Update. The game draws buildings in LateUpdate before the camera
        /// moves for the frame, so the camera already stands where the game will cull from.
        /// </summary>
        public static void BeginFrame()
        {
            var gpui = GameMain.localPlanet?.factoryModel?.gpuiManager;
            if (Enabled && gpui?.activeFactory != null) Launch(gpui);
        }

        [HarmonyPatch(typeof(GPUInstancingManager), nameof(GPUInstancingManager.Render))]
        [HarmonyPrefix]
        private static void BeforeRender(GPUInstancingManager __instance)
        {
            if (!Enabled || __instance.activeFactory == null)
            {
                Workers.Wait(Workers.Entities);
                Job.Clear();
                Chunks.Clear();
                return;
            }
            if (_launched != Time.frameCount || _launchedFor != __instance || Inputs(__instance) != (_eye, _fwd, _cullDot, _radius, _lodMul)) Launch(__instance);
        }

        /// <summary>The inputs the game passes to each renderer's culling.</summary>
        private static (Vector3, Vector3, float, float, float) Inputs(GPUInstancingManager gpui)
        {
            var cam = GameCamera.main;
            float cullDot = Mathf.Cos(Mathf.Atan(Mathf.Tan(cam.fieldOfView * ((float)Math.PI / 180f) * 0.5f) * cam.aspect * 1.05f));
            return (cam.transform.position, cam.transform.forward, cullDot, gpui.activePlanet.realRadius, Shader.GetGlobalFloat(LodMulId));
        }

        private static void Launch(GPUInstancingManager gpui)
        {
            Workers.Wait(Workers.Entities);
            Job.Clear();
            Chunks.Clear();
            var planet = gpui.activePlanet;
            (_eye, _fwd, _cullDot, _radius, _lodMul) = Inputs(gpui);
            // The camera moves after the game culls buildings and before Unity fits the cascades, so they are widened
            // by 1.5 times the camera's last turn and move, like the belt and item views.
            var cam = GameCamera.main;
            var rot = cam.transform.rotation;
            float turn = _posed ? Quaternion.Angle(_lastRot, rot) + Mathf.Abs(cam.fieldOfView - _lastFov) : 0f;
            float move = _posed ? (_eye - _lastEye).magnitude : 0f;
            (_lastEye, _lastRot, _lastFov, _posed) = (_eye, rot, cam.fieldOfView, true);
            _cascades = new Cascades(cam, FrameCulling.LightDirection(), _radius - 5f, move * 1.5f + 1f, turn * 1.5f + 2f);
            float cullingRadius = LDB.themes.Select(planet.theme).CullingRadius;
            float natural = GameMain.data.gameDesc.isSandboxMode ? cullingRadius - 10f : cullingRadius;
            var renderers = gpui.objectRenderers;
            var prebuilds = gpui.prebuildRenderers;
            for (int i = 0; i < renderers.Length; i++)
            {
                float radius = cullingRadius;
                var r = renderers[i];
                if (r != null)
                {
                    var type = gpui.objectTypes[i];
                    if (type is EObjectType.Vein or EObjectType.Vegetable) radius = natural;
                    Add(r, radius);
                }
                if (prebuilds[i] != null) Add(prebuilds[i], radius);
            }
            _launched = Time.frameCount;
            _launchedFor = gpui;
            if (Chunks.Count > 0) Workers.Begin(Workers.Entities, Chunks.Count, RunChunk);
        }

        private static void Add(ObjectRenderer r, float cullingRadius)
        {
            if (r.instCursor <= 1 || r.lodBatches == null || r.objectDesc == null || r.objectDesc.lodCount == 0) return;
            var t = Targets.GetValue(r, key => new Target { Renderer = key });
            t.CullingRadius = cullingRadius;
            t.Frame = Time.frameCount;
            int cursor = Math.Min(r.instCursor, r.instPool.Length);
            if (!t.Measured)
            {
                // Buildings stand upright on their base, so their meshes' local y is height above the ground. Animated
                // parts can reach past the meshes' bounds, up to the culling height the game gives the model.
                float top = r.objectDesc.cullingHeight, side = 0f;
                for (int l = 0; l < r.objectDesc.lodCount; l++)
                {
                    var bounds = r.objectDesc.lodMeshes[l].bounds;
                    top = Mathf.Max(top, bounds.max.y);
                    side = Mathf.Max(side, Mathf.Sqrt(Mathf.Max(bounds.min.x * bounds.min.x, bounds.max.x * bounds.max.x) + Mathf.Max(bounds.min.z * bounds.min.z, bounds.max.z * bounds.max.z)));
                }
                t.Height = top;
                t.Radius = side + 1f;
                // Trees grow up to a few times their mesh, and an inserter's arm stretches to its target a few meters away.
                if (r is VegeRenderer)
                {
                    t.Height *= 3f;
                    t.Radius *= 3f;
                }
                else if (r is InserterRenderer) t.Radius += 5f;
                t.Measured = true;
            }
            t.Shadows = false;
            if (_cascades.Valid)
                foreach (var b in r.lodBatches)
                    t.Shadows |= b.castShadow > 0;
            for (int l = 0; l < Math.Min(r.objectDesc.lodCount, MaxLods); l++)
            {
                if (t.Lists[l] == null || t.Lists[l].Length < r.instPool.Length)
                {
                    t.Lists[l] = new uint[r.instPool.Length];
                    t.Merged[l] = new uint[r.instPool.Length];
                    t.Cascade[l] = new byte[r.instPool.Length];
                }
            }
            t.FirstChunk = Chunks.Count;
            t.ChunkCount = (cursor + ChunkSize - 1) / ChunkSize;
            if (t.ChunkCounts.Length < t.ChunkCount * MaxLods) t.ChunkCounts = new int[t.ChunkCount * MaxLods];
            for (int c = 0; c < t.ChunkCount; c++) Chunks.Add((t, c * ChunkSize, Math.Min(cursor, (c + 1) * ChunkSize), c));
            Job.Add(t);
        }

        [HarmonyPatch(typeof(ObjectRenderer), nameof(ObjectRenderer.Free))]
        [HarmonyPostfix]
        private static void Free(ObjectRenderer __instance)
        {
            if (!Targets.TryGetValue(__instance, out var t)) return;
            foreach (var c in t.CascadeCounts) c?.Release();
            Targets.Remove(__instance);
        }

        [HarmonyPatch(typeof(GPUInstancingManager), nameof(GPUInstancingManager.Render))]
        [HarmonyPostfix]
        private static void AfterRender()
        {
            Workers.Wait(Workers.Entities);
            Job.Clear();
            Chunks.Clear();
            _current = null;
        }

        private static readonly Action<int> RunChunk = i =>
        {
            var (t, start, end, chunk) = Chunks[i];
            Cull(t, start, end, chunk);
        };

        /// <summary>The game's LODCulling compute kernel, instance for instance.</summary>
        private static unsafe void Cull(Target t, int start, int end, int chunk)
        {
            var r = t.Renderer;
            var desc = r.objectDesc;
            int lods = Math.Min(desc.lodCount, MaxLods);
            float h = desc.cullingHeight;
            float ex = _eye.x, ey = _eye.y, ez = _eye.z, fx = _fwd.x, fy = _fwd.y, fz = _fwd.z;
            float cullDot = _cullDot;
            float sphere = _radius + t.CullingRadius;
            float sphere2 = sphere * sphere;
            float eye2 = ex * ex + ey * ey + ez * ez;
            bool inside = sphere2 >= eye2;
            float lod0 = desc.lodDistances[0] * desc.lodDistances[0] * _lodMul;
            float lod1 = lods > 1 ? desc.lodDistances[1] * desc.lodDistances[1] * _lodMul : -1f;
            float lod2 = lods > 2 ? desc.lodDistances[2] * desc.lodDistances[2] * _lodMul : -1f;
            float lod3 = lods > 3 ? desc.lodDistances[3] * desc.lodDistances[3] * _lodMul : -1f;
            int n0 = start, n1 = start, n2 = start, n3 = start;
            var l0 = t.Lists[0];
            var l1 = lods > 1 ? t.Lists[1] : l0;
            var l2 = lods > 2 ? t.Lists[2] : l0;
            var l3 = lods > 3 ? t.Lists[3] : l0;
            var c0 = t.Cascade[0];
            var c1 = lods > 1 ? t.Cascade[1] : c0;
            var c2 = lods > 2 ? t.Cascade[2] : c0;
            var c3 = lods > 3 ? t.Cascade[3] : c0;
            bool shadows = t.Shadows;
            var cascades = _cascades;
            float height = t.Height, radius = t.Radius;
            fixed (GPUOBJECT* pool = r.instPool)
            {
                for (int i = start; i < end; i++)
                {
                    GPUOBJECT* o = pool + i;
                    if (o->objId == 0) continue;
                    float px = o->posx, py = o->posy, pz = o->posz;
                    float raise = h / Mathf.Sqrt(px * px + py * py + pz * pz);
                    // The instance's center, raised by its culling height along the planet's up.
                    float cx = px * raise + px - ex, cy = py * raise + py - ey, cz = pz * raise + pz - ez;
                    float d = Mathf.Sqrt(cx * cx + cy * cy + cz * cz);
                    if (d >= 0.1f)
                    {
                        float invD = 1f / d;
                        float cos = (cx * fx + cy * fy + cz * fz) * invD;
                        if (cos < cullDot - h * invD * 2f && d > 30f && (d > 70f || d > h * 3f)) continue;
                        if (inside) continue;
                        // Hidden behind the culling sphere when the ray toward the instance enters it first.
                        float along = -(cx * ex + cy * ey + cz * ez) * invD;
                        if (along > 0f && sphere >= along - d)
                        {
                            float disc = sphere2 - (eye2 - along * along);
                            if (disc >= 0f && d >= along - Mathf.Sqrt(disc)) continue;
                        }
                    }
                    float dx = px - ex, dy = py - ey, dz = pz - ez;
                    float dist2 = dx * dx + dy * dy + dz * dz;
                    if (dist2 >= lod0 && dist2 >= lod1 && dist2 >= lod2 && dist2 >= lod3) continue;
                    byte first = shadows ? (byte)cascades.First(px, py, pz, height, radius) : (byte)0;
                    if (dist2 < lod0)
                    {
                        c0[n0] = first;
                        l0[n0++] = (uint)i;
                    }
                    else if (dist2 < lod1)
                    {
                        c1[n1] = first;
                        l1[n1++] = (uint)i;
                    }
                    else if (dist2 < lod2)
                    {
                        c2[n2] = first;
                        l2[n2++] = (uint)i;
                    }
                    else
                    {
                        c3[n3] = first;
                        l3[n3++] = (uint)i;
                    }
                }
            }
            int at = chunk * MaxLods;
            t.ChunkCounts[at] = n0 - start;
            t.ChunkCounts[at + 1] = n1 - start;
            t.ChunkCounts[at + 2] = n2 - start;
            t.ChunkCounts[at + 3] = n3 - start;
        }

        private static readonly MethodBase[] RenderMethods =
        {
            AccessTools.DeclaredMethod(typeof(ObjectRenderer), nameof(ObjectRenderer.Render)),
            AccessTools.DeclaredMethod(typeof(InserterRenderer), nameof(InserterRenderer.Render)),
            AccessTools.DeclaredMethod(typeof(LabRenderer), nameof(LabRenderer.Render)),
            AccessTools.DeclaredMethod(typeof(DynamicRenderer), nameof(DynamicRenderer.Render)),
            AccessTools.DeclaredMethod(typeof(VegeRenderer), nameof(VegeRenderer.Render)),
        };

        [HarmonyPatch]
        private static class RenderPatch
        {
            private static IEnumerable<MethodBase> TargetMethods() => RenderMethods;

            private static void Prefix(ObjectRenderer __instance, Vector3 camPos, Vector3 camFwd, float camCullDot, float planetRadius, float cullingRadius)
            {
                _current = null;
                if (Job.Count == 0 || !Targets.TryGetValue(__instance, out var t) || t.Frame != Time.frameCount) return;
                // Renderers drawn with other inputs, such as for blueprints, keep the game's culling.
                if (camPos != _eye || camFwd != _fwd || camCullDot != _cullDot || planetRadius != _radius || cullingRadius != t.CullingRadius) return;
                _current = t;
            }

            private static void Postfix() => _current = null;

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                foreach (var ins in instructions)
                {
                    if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) && ins.operand is MethodInfo m && Replacements.TryGetValue(m, out var with))
                    {
                        ins.opcode = OpCodes.Call;
                        ins.operand = with;
                    }
                    yield return ins;
                }
            }
        }

        private static readonly Dictionary<MethodInfo, MethodInfo> Replacements = new()
        {
            [AccessTools.Method(typeof(ComputeShader), nameof(ComputeShader.Dispatch), new[] { typeof(int), typeof(int), typeof(int), typeof(int) })] = AccessTools.Method(typeof(EntityCulling), nameof(Dispatch)),
            [AccessTools.Method(typeof(ComputeShader), nameof(ComputeShader.SetVector), new[] { typeof(string), typeof(Vector4) })] = AccessTools.Method(typeof(EntityCulling), nameof(SetVector)),
            [AccessTools.Method(typeof(ComputeShader), nameof(ComputeShader.SetFloat), new[] { typeof(string), typeof(float) })] = AccessTools.Method(typeof(EntityCulling), nameof(SetFloat)),
            [AccessTools.Method(typeof(ComputeShader), nameof(ComputeShader.SetInt), new[] { typeof(string), typeof(int) })] = AccessTools.Method(typeof(EntityCulling), nameof(SetInt)),
            [AccessTools.Method(typeof(ComputeShader), nameof(ComputeShader.SetBuffer), new[] { typeof(int), typeof(string), typeof(ComputeBuffer) })] = AccessTools.Method(typeof(EntityCulling), nameof(SetBuffer)),
            [AccessTools.Method(typeof(BatchRenderer), nameof(BatchRenderer.Render))] = AccessTools.Method(typeof(EntityCulling), nameof(RenderBatch)),
            [AccessTools.Method(typeof(BatchRenderer), nameof(BatchRenderer.SetAdditionalBuffer), new[] { typeof(string), typeof(ComputeBuffer) })] = AccessTools.Method(typeof(EntityCulling), nameof(SetAdditionalBufferByName)),
            [AccessTools.Method(typeof(BatchRenderer), nameof(BatchRenderer.SetAdditionalBuffer), new[] { typeof(int), typeof(ComputeBuffer) })] = AccessTools.Method(typeof(EntityCulling), nameof(SetAdditionalBufferById)),
            [AccessTools.Method(typeof(BatchRenderer), nameof(BatchRenderer.SetAdditionalFloat))] = AccessTools.Method(typeof(EntityCulling), nameof(SetAdditionalFloat)),
        };

        private static void SetVector(ComputeShader cs, string name, Vector4 value)
        {
            if (_current == null) cs.SetVector(name, value);
        }

        private static void SetFloat(ComputeShader cs, string name, float value)
        {
            if (_current == null) cs.SetFloat(name, value);
        }

        private static void SetInt(ComputeShader cs, string name, int value)
        {
            if (_current == null) cs.SetInt(name, value);
        }

        private static void SetBuffer(ComputeShader cs, int kernel, string name, ComputeBuffer buffer)
        {
            if (_current == null) cs.SetBuffer(kernel, name, buffer);
        }

        /// <summary>Fills each LOD batch's instance list from the worker results instead of running the compute shader.</summary>
        private static void Dispatch(ComputeShader cs, int kernel, int x, int y, int z)
        {
            var t = _current;
            if (t == null)
            {
                cs.Dispatch(kernel, x, y, z);
                return;
            }
            Workers.Wait(Workers.Entities);
            if (Workers.Entities.Error != null)
            {
                Plugin.Log.LogError($"Culling failed and is now off: {Workers.Entities.Error}");
                Workers.Entities.Error = null;
                Plugin.DisableCulling();
            }
            var batches = t.Renderer.lodBatches;
            for (int l = 0; l < batches.Length && l < MaxLods; l++)
            {
                var b = batches[l];
                var ids = b.idBuffer;
                int n = Merge(t, l, b.castShadow > 0);
                n = Math.Min(n, ids.count);
                t.Counts[l] = n;
                if (n > 0) ids.SetData(t.Merged[l], 0, 0, n);
                ids.SetCounterValue((uint)n);
                t.Shadowless[l] = false;
                if (n == 0 || !t.Shadows || b.castShadow <= 0) continue;
                var counts = t.CascadeCounts[l] ??= new CascadeCounts();
                t.Shadowless[l] = counts.Prefix[Cascades.Count - 1] == 0;
                for (int k = 0; k <= Cascades.Count; k++) counts.Prefix[k] = Math.Min(counts.Prefix[k], n);
                counts.Upload();
                for (int s = 0; s < Math.Min(b.castShadow, b.subCount); s++)
                    ShadowCounts.Add(b.argBuffer, (b.argOffset + s * 5 + 1) * 4, counts);
            }
        }

        /// <summary>Joins the chunks' instances of one LOD, ordered by nearest shadow cascade when the batch casts shadows.</summary>
        private static int Merge(Target t, int lod, bool shadows)
        {
            var list = t.Lists[lod];
            var merged = t.Merged[lod];
            if (!shadows || !t.Shadows)
            {
                int n = 0;
                for (int c = 0; c < t.ChunkCount; c++)
                {
                    int count = t.ChunkCounts[c * MaxLods + lod];
                    Array.Copy(list, c * ChunkSize, merged, n, count);
                    n += count;
                }
                return n;
            }
            var cascade = t.Cascade[lod];
            var bucket = Bucket;
            Array.Clear(bucket, 0, bucket.Length);
            for (int c = 0; c < t.ChunkCount; c++)
                for (int i = c * ChunkSize, end = i + t.ChunkCounts[c * MaxLods + lod]; i < end; i++)
                    bucket[cascade[i]]++;
            var counts = t.CascadeCounts[lod] ??= new CascadeCounts();
            int at = 0;
            for (int k = 0; k <= Cascades.Count; k++)
            {
                int size = bucket[k];
                bucket[k] = at;
                at += size;
                counts.Prefix[k] = at;
            }
            for (int c = 0; c < t.ChunkCount; c++)
                for (int i = c * ChunkSize, end = i + t.ChunkCounts[c * MaxLods + lod]; i < end; i++)
                    merged[bucket[cascade[i]]++] = list[i];
            return at;
        }

        private static bool Empty(BatchRenderer b) => _current != null && b.lod < MaxLods && _current.Counts[b.lod] == 0;

        private static void RenderBatch(BatchRenderer b)
        {
            if (Empty(b)) return;
            if (_current == null || b.lod >= MaxLods || !_current.Shadowless[b.lod])
            {
                b.Render();
                return;
            }
            // No instance's shadow reaches a cascade, so Unity need not submit the batch to the shadow passes.
            int cast = b.castShadow;
            b.castShadow = 0;
            b.Render();
            b.castShadow = cast;
        }

        private static void SetAdditionalBufferByName(BatchRenderer b, string name, ComputeBuffer buffer)
        {
            if (!Empty(b)) b.SetAdditionalBuffer(name, buffer);
        }

        private static void SetAdditionalBufferById(BatchRenderer b, int id, ComputeBuffer buffer)
        {
            if (!Empty(b)) b.SetAdditionalBuffer(id, buffer);
        }

        private static void SetAdditionalFloat(BatchRenderer b, string name, float value)
        {
            if (!Empty(b)) b.SetAdditionalFloat(name, value);
        }
    }
}
