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
    /// Uploads the factory's animation and sign pools only up to their cursors, and only after a simulation tick
    /// could have changed them. The game uploads every pool in full every frame, about 2 MB in a large factory.
    /// </summary>
    internal static class AnimUploads
    {
        public static bool Enabled = true;

        private sealed class Uploaded
        {
            public Array? Pool;
            public long Tick = -1;
            public int Count = -1;
        }

        private static readonly ConditionalWeakTable<ComputeBuffer, Uploaded> State = new();
        private static PlanetFactory? _factory;

        [HarmonyPatch(typeof(FactoryModel), nameof(FactoryModel.DrawInstancedBatches))]
        [HarmonyPrefix]
        private static void Before(FactoryModel __instance) => _factory = __instance.planet?.factory;

        [HarmonyPatch(typeof(FactoryModel), nameof(FactoryModel.DrawInstancedBatches))]
        [HarmonyPostfix]
        private static void After() => _factory = null;

        [HarmonyPatch(typeof(FactoryModel), nameof(FactoryModel.DrawInstancedBatches))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var setData = AccessTools.Method(typeof(ComputeBuffer), nameof(ComputeBuffer.SetData), new[] { typeof(Array) });
            foreach (var ins in instructions)
            {
                if (ins.Calls(setData))
                {
                    ins.opcode = OpCodes.Call;
                    ins.operand = AccessTools.Method(typeof(AnimUploads), nameof(SetData));
                }
                yield return ins;
            }
        }

        /// <summary>How many of a pool's entries are in use, or -1 for a pool this does not know.</summary>
        private static int Cursor(PlanetFactory f, Array pool)
        {
            if (pool == f.entityAnimPool || pool == f.entitySignPool) return f.entityCursor;
            if (pool == f.craftAnimPool) return f.craftCursor;
            if (pool == f.veinAnimPool) return f.veinCursor;
            if (pool == f.enemyAnimPool) return f.enemyCursor;
            return -1;
        }

        private static void SetData(ComputeBuffer buffer, Array pool)
        {
            int count = Enabled && _factory != null ? Cursor(_factory, pool) : -1;
            if (count < 0 || count > pool.Length)
            {
                buffer.SetData(pool);
                return;
            }
            var state = State.GetValue(buffer, _ => new Uploaded());
            long tick = GameMain.gameTick;
            // Paused, only UI and build tools change the pools, and they change them outside ticks.
            if (state.Pool == pool && state.Count == count && state.Tick == tick && !GameMain.isPaused) return;
            buffer.SetData(pool, 0, 0, count);
            (state.Pool, state.Count, state.Tick) = (pool, count, tick);
        }
    }
}
