using System;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace GeosPerformance
{
    /// <summary>Draws only the belt segments the main camera can see. The game draws every belt on the planet in every pass.</summary>
    internal static class BeltCulling
    {
        public static bool Enabled = true;

        private static readonly ConditionalWeakTable<BeltRenderingBatch, BeltTarget> Targets = new();

        [HarmonyPatch(typeof(BeltRenderingBatch), nameof(BeltRenderingBatch.Free))]
        [HarmonyPrefix]
        private static void Free(BeltRenderingBatch __instance)
        {
            if (!Targets.TryGetValue(__instance, out var t)) return;
            t.Release();
            Targets.Remove(__instance);
        }

        [HarmonyPatch(typeof(BeltRenderingBatch), nameof(BeltRenderingBatch.AddNode))]
        [HarmonyPatch(typeof(BeltRenderingBatch), nameof(BeltRenderingBatch.AddNodeNoRefresh))]
        [HarmonyPatch(typeof(BeltRenderingBatch), nameof(BeltRenderingBatch.RemoveNode))]
        [HarmonyPostfix]
        private static void NodesChanged(BeltRenderingBatch __instance)
        {
            if (Targets.TryGetValue(__instance, out var t)) t.Changed = true;
        }

        private static bool OnLocalPlanet(BeltRenderingBatch batch)
        {
            var batches = GameMain.localPlanet?.factory?.cargoTraffic?.beltRenderingBatch;
            if (batches == null) return false;
            foreach (var b in batches)
                if (b == batch) return true;
            return false;
        }

        [HarmonyPatch(typeof(BeltRenderingBatch), nameof(BeltRenderingBatch.Draw))]
        [HarmonyPrefix]
        private static bool Draw(BeltRenderingBatch __instance, Camera _cam)
        {
            // Culling works in the local planet's space, where the planet sits at the origin.
            if (!Enabled || _cam == null || _cam != GameCamera.main || !OnLocalPlanet(__instance)) return true;
            var b = __instance;
            if (b.nodeCursor - b.nodeRecycleCursor <= 0) return false;
            var t = Targets.GetValue(b, key => new BeltTarget(key));
            t.Draw(_cam);
            FrameCulling.Register(t);
            return false;
        }
    }

    internal sealed class BeltTarget : ICullTarget
    {
        private static readonly Bounds Everywhere = new(Vector3.zero, new Vector3(10000f, 10000f, 10000f));
        private static readonly int AnchorId = Shader.PropertyToID("_Buffer");
        private static readonly int StateId = Shader.PropertyToID("_BeltStateBuffer");
        private const int ChunkSize = 8192;

        private readonly BeltRenderingBatch _batch;
        private ComputeBuffer? _anchorBuffer, _stateBuffer;
        private readonly ComputeBuffer _args = new(5, 4, ComputeBufferType.IndirectArguments);
        private readonly uint[] _argArray = new uint[5];
        private readonly MaterialPropertyBlock _props = new();
        private BeltAnchor[] _anchorStaging = new BeltAnchor[128];
        private float[] _stateStaging = new float[128];
        private int[] _counts = new int[4];
        private BeltAnchor[] _anchors = null!;
        private float[] _states = null!;
        private int _width, _instances, _chunks;
        private View _view;
        private int _pending, _total;
        private BeltAnchor[] _anchorPacked = new BeltAnchor[128];
        private float[] _statePacked = new float[128];

        /// <summary>Each culled segment's nearest shadow cascade, at its index in the staging arrays divided by the width.</summary>
        private byte[] _cascade = new byte[128];

        private readonly CascadeCounts _cascades = new();
        private readonly int[] _bucket = new int[Cascades.Count + 1];
        private const float BeltReach = 1.5f;

        /// <summary>
        /// Each segment's bounding sphere as center x, y, z, radius, and the squared distance from the planet's center
        /// to its top; nodes only move when belts are built or removed.
        /// </summary>
        private float[] _spheres = new float[128];

        private BeltAnchor[]? _bounded;
        private bool _rebuild;

        /// <summary>Set when the game adds or removes nodes, so the next cull rebuilds the spheres.</summary>
        public bool Changed = true;

        public BeltTarget(BeltRenderingBatch batch) => _batch = batch;

        public int LastDrawn { get; private set; } = -1;
        public bool Alive { get; private set; } = true;
        public int Visible { get; private set; }
        public int Total { get; private set; }

        public void Release()
        {
            Alive = false;
            _anchorBuffer?.Release();
            _stateBuffer?.Release();
            _anchorBuffer = _stateBuffer = null;
            _args.Release();
            _cascades.Release();
        }

        /// <summary>Submits the draw on the main thread; the segments it reads are uploaded before the camera renders.</summary>
        public void Draw(Camera camera)
        {
            LastDrawn = Time.frameCount;
            var b = _batch;
            if (_anchorBuffer == null || _anchorBuffer.count < b.nodeCapacity)
            {
                _anchorBuffer?.Release();
                _stateBuffer?.Release();
                _anchorBuffer = new ComputeBuffer(b.nodeCapacity, 32, ComputeBufferType.Default);
                _stateBuffer = new ComputeBuffer(b.nodeCapacity, 4, ComputeBufferType.Default);
                // New buffers hold no belts until the next upload.
                _argArray[1] = 0;
            }
            Mesh mesh = Configs.builtin.beltMesh[b.batchIndex];
            if (b.beltMat == null) b.beltMat = UnityEngine.Object.Instantiate(Configs.builtin.beltMat[b.batchIndex]);
            _argArray[0] = mesh.GetIndexCount(0);
            _args.SetData(_argArray);
            _props.SetBuffer(AnchorId, _anchorBuffer);
            _props.SetBuffer(StateId, _stateBuffer);
            Graphics.DrawMeshInstancedIndirect(mesh, 0, b.beltMat, Everywhere, _args, 0, _props, ShadowCastingMode.On, true, 0, camera);
        }

        public int Prepare(View view)
        {
            _chunks = 0;
            var b = _batch;
            if (b.nodePool == null || b.statePool == null || !Alive) return 0;
            _anchors = b.nodePool;
            _states = b.statePool;
            _width = b.nodeWidth;
            _instances = Math.Min(b.nodeCursor, Math.Min(_anchors.Length, _states.Length)) / _width;
            _view = view;
            _chunks = (_instances + ChunkSize - 1) / ChunkSize;
            if (_anchorStaging.Length < _anchors.Length) _anchorStaging = new BeltAnchor[_anchors.Length];
            if (_stateStaging.Length < _anchors.Length) _stateStaging = new float[_anchors.Length];
            if (_anchorPacked.Length < _anchors.Length) _anchorPacked = new BeltAnchor[_anchors.Length];
            if (_statePacked.Length < _anchors.Length) _statePacked = new float[_anchors.Length];
            if (_cascade.Length < _instances) _cascade = new byte[_anchors.Length / _width + 1];
            _rebuild = Changed || _bounded != _anchors || _spheres.Length < _instances * 5;
            if (_spheres.Length < _instances * 5) _spheres = new float[(_anchors.Length / _width + 1) * 5];
            Changed = false;
            _bounded = _anchors;
            if (_counts.Length < _chunks) _counts = new int[_chunks];
            Total = _instances;
            _pending = _chunks;
            return _chunks;
        }

        public unsafe void Run(int k)
        {
            int width = _width;
            int start = k * ChunkSize, end = Math.Min(_instances, start + ChunkSize);
            View v = _view;
            int n = 0;
            fixed (BeltAnchor* anchors = _anchors)
            fixed (float* states = _states)
            fixed (BeltAnchor* anchorOut = _anchorStaging)
            fixed (float* stateOut = _stateStaging)
            {
                BeltAnchor* ao = anchorOut + start * width;
                float* so = stateOut + start * width;
                bool rebuild = _rebuild;
                fixed (float* spheres = _spheres)
                    for (int i = start; i < end; i++)
                    {
                        BeltAnchor* a = anchors + i * width;
                        float* sphere = spheres + i * 5;
                        if (rebuild) Bound(a, width, sphere);
                        // Unoccupied segments have a negative radius and draw nothing.
                        float r = sphere[3];
                        if (r < 0f) continue;
                        float cx = sphere[0], cy = sphere[1], cz = sphere[2];
                        if (!v.ContainsOrShadows(cx, cy, cz, r, sphere[4])) continue;
                        _cascade[start + n] = (byte)v.Cascades.First(cx, cy, cz, 0f, r);
                        float* st = states + i * width;
                        for (int j = 0; j < width; j++)
                        {
                            ao[n * width + j] = a[j];
                            so[n * width + j] = st[j];
                        }
                        n++;
                    }
            }
            _counts[k] = n;
            if (Interlocked.Decrement(ref _pending) == 0) Pack();
        }

        /// <summary>A sphere around a segment's nodes and the belt drawn along them, or a negative radius when the segment is empty.</summary>
        private static unsafe void Bound(BeltAnchor* a, int width, float* sphere)
        {
            // Occupied nodes have t > 1; removed ones are reset to 0.
            if (a->t <= 1f)
            {
                sphere[3] = -1f;
                return;
            }
            float minX = a->pos.x, minY = a->pos.y, minZ = a->pos.z, maxX = minX, maxY = minY, maxZ = minZ;
            for (int j = 1; j < width; j++)
            {
                var p = a[j].pos;
                minX = Math.Min(minX, p.x);
                minY = Math.Min(minY, p.y);
                minZ = Math.Min(minZ, p.z);
                maxX = Math.Max(maxX, p.x);
                maxY = Math.Max(maxY, p.y);
                maxZ = Math.Max(maxZ, p.z);
            }
            float cx = (minX + maxX) * 0.5f, cy = (minY + maxY) * 0.5f, cz = (minZ + maxZ) * 0.5f;
            float r2 = 0f;
            for (int j = 0; j < width; j++)
            {
                float dx = a[j].pos.x - cx, dy = a[j].pos.y - cy, dz = a[j].pos.z - cz;
                r2 = Math.Max(r2, dx * dx + dy * dy + dz * dz);
            }
            // The belt mesh reaches about a meter past its nodes.
            float r = Mathf.Sqrt(r2) + BeltReach;
            float top = Mathf.Sqrt(cx * cx + cy * cy + cz * cz) + r;
            (sphere[0], sphere[1], sphere[2], sphere[3], sphere[4]) = (cx, cy, cz, r, top * top);
        }

        /// <summary>Packs every chunk's segments together ordered by nearest cascade, so each cascade draws a prefix; runs on the worker that finishes the last chunk.</summary>
        private unsafe void Pack()
        {
            int width = _width;
            var bucket = _bucket;
            Array.Clear(bucket, 0, bucket.Length);
            for (int k = 0; k < _chunks; k++)
                for (int i = k * ChunkSize, end = i + _counts[k]; i < end; i++)
                    bucket[_cascade[i]]++;
            var prefix = _cascades.Prefix;
            int at = 0;
            for (int b = 0; b <= Cascades.Count; b++)
            {
                int size = bucket[b];
                bucket[b] = at;
                at += size;
                prefix[b] = at;
            }
            fixed (BeltAnchor* anchorFrom = _anchorStaging, anchorTo = _anchorPacked)
            fixed (float* stateFrom = _stateStaging, stateTo = _statePacked)
            fixed (byte* cascade = _cascade)
            {
                for (int k = 0; k < _chunks; k++)
                    for (int i = k * ChunkSize, end = i + _counts[k]; i < end; i++)
                    {
                        int to = bucket[cascade[i]]++;
                        BeltAnchor* af = anchorFrom + i * width, at2 = anchorTo + to * width;
                        float* sf = stateFrom + i * width, st2 = stateTo + to * width;
                        for (int j = 0; j < width; j++)
                        {
                            at2[j] = af[j];
                            st2[j] = sf[j];
                        }
                    }
            }
            _total = at;
        }

        /// <summary>Each chunk wrote its segments at the chunk's start; this packs them into the GPU buffers.</summary>
        public void Upload()
        {
            if (!Alive || _anchorBuffer == null || _stateBuffer == null) return;
            int width = _width;
            int n = _chunks == 0 ? 0 : Math.Min(_total, _anchorBuffer.count / width);
            if (n > 0)
            {
                _anchorBuffer.SetData(_anchorPacked, 0, 0, n * width);
                _stateBuffer.SetData(_statePacked, 0, 0, n * width);
            }
            _argArray[1] = (uint)n;
            _args.SetData(_argArray);
            Visible = n;
            _anchors = null!;
            _states = null!;
            if (n == 0) return;
            var prefix = _cascades.Prefix;
            for (int b = 0; b <= Cascades.Count; b++) prefix[b] = Math.Min(prefix[b], n);
            _cascades.Upload();
            ShadowCounts.Add(_args, 4, _cascades);
        }
    }
}
