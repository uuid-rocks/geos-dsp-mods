using System;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace GeosPerformance
{
    /// <summary>
    /// Draws only the belt cargo the main camera can see or whose shadow it can see, and by default casts shadows only
    /// from cargo within the first three shadow cascades. The game draws every cargo on the planet in the camera pass
    /// and in every shadow cascade.
    /// </summary>
    internal static class CargoCulling
    {
        public static bool Enabled = true;
        public static bool DistantShadows;

        private static readonly ConditionalWeakTable<CargoContainer, CargoTarget> Targets = new();

        [HarmonyPatch(typeof(CargoContainer), nameof(CargoContainer.Free))]
        [HarmonyPostfix]
        private static void Free(CargoContainer __instance) => Release(__instance);

        /// <summary>A factory's cargo outlives its display when the player leaves the planet.</summary>
        [HarmonyPatch(typeof(PlanetFactory), nameof(PlanetFactory.UnloadDisplay))]
        [HarmonyPostfix]
        private static void UnloadDisplay(PlanetFactory __instance)
        {
            if (__instance.cargoContainer != null) Release(__instance.cargoContainer);
        }

        private static void Release(CargoContainer container)
        {
            if (!Targets.TryGetValue(container, out var t)) return;
            t.Release();
            Targets.Remove(container);
        }

        [HarmonyPatch(typeof(CargoContainer), nameof(CargoContainer.Draw))]
        [HarmonyPrefix]
        private static bool Draw(CargoContainer __instance, Camera _cam)
        {
            // Culling works in the local planet's space, where the planet sits at the origin.
            if (!Enabled || _cam == null || _cam != GameCamera.main || GameMain.localPlanet?.factory?.cargoContainer != __instance) return true;
            var c = __instance;
            if (c.cargoCount <= 0) return false;
            var t = Targets.GetValue(c, key => new CargoTarget(key));
            t.Draw(_cam);
            FrameCulling.Register(t);
            return false;
        }
    }

    internal sealed class CargoTarget : ICullTarget
    {
        private static readonly Bounds Everywhere = new(Vector3.zero, new Vector3(10000f, 10000f, 10000f));
        private static readonly int BufferId = Shader.PropertyToID("_Buffer");
        private const int ChunkSize = 16384;

        private sealed class Batch
        {
            public ComputeBuffer? Buffer;
            public readonly ComputeBuffer Args = new(5, 4, ComputeBufferType.IndirectArguments);
            public readonly uint[] ArgArray = new uint[5];
            public readonly MaterialPropertyBlock Props = new();
            public Cargo[] Staging = new Cargo[1024];
            public int[] Counts = new int[4];

            /// <summary>The chunks' cargo packed together, nearest cascade first for the near batch.</summary>
            public Cargo[] Packed = new Cargo[1024];

            /// <summary>Each near cargo's nearest shadow cascade, beside it in <see cref="Staging"/>.</summary>
            public byte[] Cascade = new byte[1024];

            public int Total;

            public void Release()
            {
                Buffer?.Release();
                Buffer = null;
                Args.Release();
            }
        }

        private readonly CargoContainer _container;
        private readonly Batch _near = new(), _far = new();
        private Cargo[] _pool = null!;
        private int _cursor, _chunks;
        private View _view;
        private float _nearShadow2;
        private int _pending;
        private readonly CascadeCounts _cascades = new();
        private readonly int[] _bucket = new int[Cascades.Count + 1];

        public CargoTarget(CargoContainer container) => _container = container;

        public int LastDrawn { get; private set; } = -1;
        public bool Alive { get; private set; } = true;
        public int Visible { get; private set; }
        public int Total { get; private set; }

        public void Release()
        {
            Alive = false;
            _near.Release();
            _far.Release();
            _cascades.Release();
        }

        /// <summary>Submits the draws on the main thread; the instances they read are uploaded before the camera renders.</summary>
        public void Draw(Camera camera)
        {
            LastDrawn = Time.frameCount;
            var c = _container;
            if (c.cargoMatInst == null) c.cargoMatInst = UnityEngine.Object.Instantiate(Configs.builtin.cargoMat);
            c.cargoMatInst.SetTexture("_MainTex", GameMain.iconSet.texture);
            c.cargoMatInst.SetBuffer("_IndexBuffer", GameMain.iconSet.itemIconIndexBuffer);
            Mesh mesh = Configs.builtin.cargoMesh;
            Submit(_near, mesh, ShadowCastingMode.On, camera);
            Submit(_far, mesh, ShadowCastingMode.Off, camera);
        }

        private void Submit(Batch b, Mesh mesh, ShadowCastingMode shadows, Camera camera)
        {
            if (b.Buffer == null || b.Buffer.count < _container.poolCapacity)
            {
                b.Buffer?.Release();
                b.Buffer = new ComputeBuffer(_container.poolCapacity, 32, ComputeBufferType.Default);
                // A new buffer holds no cargo until the next upload.
                b.ArgArray[1] = 0;
            }
            b.ArgArray[0] = mesh.GetIndexCount(0);
            b.Args.SetData(b.ArgArray);
            b.Props.SetBuffer(BufferId, b.Buffer);
            // Unity offsets indirect instances by the bounds center, which the cargo shader does not expect, so the bounds stay centered on the planet.
            Graphics.DrawMeshInstancedIndirect(mesh, 0, _container.cargoMatInst, Everywhere, b.Args, 0, b.Props, shadows, true, 0, camera);
        }

        public int Prepare(View view)
        {
            _chunks = 0;
            var pool = _container.cargoPool;
            if (pool == null || !Alive) return 0;
            _pool = pool;
            _cursor = Math.Min(_container.cursor, pool.Length);
            _view = view;
            // Past the third of four cascades, a shadow texel is about as large as a cargo item.
            float nearShadow = CargoCulling.DistantShadows ? float.MaxValue : QualitySettings.shadowDistance * QualitySettings.shadowCascade4Split.z;
            _nearShadow2 = nearShadow * nearShadow;
            _chunks = (_cursor + ChunkSize - 1) / ChunkSize;
            Prepare(_near, pool.Length);
            Prepare(_far, pool.Length);
            if (_near.Cascade.Length < _cursor) _near.Cascade = new byte[pool.Length];
            Total = _container.cargoCount;
            _pending = _chunks;
            return _chunks;
        }

        private void Prepare(Batch b, int capacity)
        {
            if (b.Staging.Length < _cursor) b.Staging = new Cargo[capacity];
            if (b.Packed.Length < _cursor) b.Packed = new Cargo[capacity];
            if (b.Counts.Length < _chunks) b.Counts = new int[_chunks];
        }

        public unsafe void Run(int k)
        {
            int start = k * ChunkSize, end = Math.Min(_cursor, start + ChunkSize);
            View v = _view;
            float nearShadow2 = _nearShadow2;
            int nn = 0, nf = 0;
            fixed (Cargo* pool = _pool)
            fixed (Cargo* nearBase = _near.Staging)
            fixed (Cargo* farBase = _far.Staging)
            fixed (byte* cascadeBase = _near.Cascade)
            {
                Cargo* near = nearBase + start, far = farBase + start;
                byte* cascade = cascadeBase + start;
                for (Cargo* c = pool + start, last = pool + end; c < last; c++)
                {
                    // Removed cargo keeps its slot with item 0 and draws nothing.
                    if (c->item == 0) continue;
                    float x = c->position.x, y = c->position.y, z = c->position.z;
                    if (v.DistanceSquared(x, y, z) < nearShadow2)
                    {
                        if (!v.ContainsOrShadows(x, y, z)) continue;
                        cascade[nn] = (byte)v.Cascades.First(x, y, z, 0.3f, 0.3f);
                        near[nn++] = *c;
                    }
                    else if (v.Contains(x, y, z)) far[nf++] = *c;
                }
            }
            _near.Counts[k] = nn;
            _far.Counts[k] = nf;
            if (Interlocked.Decrement(ref _pending) == 0) Pack();
        }

        /// <summary>Packs every chunk's cargo together, the near batch ordered by nearest cascade so each cascade draws a prefix; runs on the worker that finishes the last chunk.</summary>
        private void Pack()
        {
            var far = _far;
            int n = 0;
            for (int k = 0; k < _chunks; k++)
            {
                Array.Copy(far.Staging, k * ChunkSize, far.Packed, n, far.Counts[k]);
                n += far.Counts[k];
            }
            far.Total = n;

            var near = _near;
            var bucket = _bucket;
            Array.Clear(bucket, 0, bucket.Length);
            for (int k = 0; k < _chunks; k++)
                for (int i = k * ChunkSize, end = i + near.Counts[k]; i < end; i++)
                    bucket[near.Cascade[i]]++;
            var prefix = _cascades.Prefix;
            int at = 0;
            for (int b = 0; b <= Cascades.Count; b++)
            {
                int size = bucket[b];
                bucket[b] = at;
                at += size;
                prefix[b] = at;
            }
            for (int k = 0; k < _chunks; k++)
                for (int i = k * ChunkSize, end = i + near.Counts[k]; i < end; i++)
                    near.Packed[bucket[near.Cascade[i]]++] = near.Staging[i];
            near.Total = at;
        }

        public void Upload()
        {
            if (!Alive) return;
            int near = Upload(_near);
            Visible = near + Upload(_far);
            _pool = null!;
            if (_chunks == 0 || _near.Buffer == null) return;
            var prefix = _cascades.Prefix;
            for (int b = 0; b <= Cascades.Count; b++) prefix[b] = Math.Min(prefix[b], near);
            _cascades.Upload();
            ShadowCounts.Add(_near.Args, 4, _cascades);
        }

        private int Upload(Batch b)
        {
            if (b.Buffer == null) return 0;
            int n = _chunks == 0 ? 0 : Math.Min(b.Total, b.Buffer.count);
            if (n > 0) b.Buffer.SetData(b.Packed, 0, 0, n);
            b.ArgArray[1] = (uint)n;
            b.Args.SetData(b.ArgArray);
            return n;
        }
    }
}
