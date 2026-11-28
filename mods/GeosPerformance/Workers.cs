using System;
using System.Threading;

namespace GeosPerformance
{
    /// <summary>Work split into chunks that run on <see cref="Workers"/>; several jobs can run at once.</summary>
    internal sealed class WorkerJob
    {
        internal Action<int> Body = null!;
        internal int Remaining;
        internal bool Running;

        /// <summary>Run number, chunk count and next unclaimed chunk in one value, so a worker can only claim a chunk of the run it read.</summary>
        internal long State;

        private long _run;

        /// <summary>The first exception a chunk threw since it was last cleared.</summary>
        public Exception? Error;

        /// <summary>Runs chunks no worker has started on the calling thread; false when none were left.</summary>
        internal bool Drain()
        {
            bool ran = false;
            while (true)
            {
                long s = Volatile.Read(ref State);
                int next = (int)(s & 0xFFFFFF), chunks = (int)((s >> 24) & 0xFFFFFF);
                if (next >= chunks) return ran;
                if (Interlocked.CompareExchange(ref State, s + 1, s) != s) continue;
                ran = true;
                try
                {
                    Body(next);
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref Error, e, null);
                }
                Interlocked.Decrement(ref Remaining);
            }
        }

        internal void Open(int chunks)
        {
            _run = (_run + 1) & 0xFFFF;
            Volatile.Write(ref State, (_run << 48) | ((long)chunks << 24));
        }
    }

    /// <summary>Background threads that run the chunks of the jobs in <see cref="Jobs"/>, without allocating.</summary>
    internal static class Workers
    {
        public static readonly int Count = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 3));

        /// <summary>Every job the workers take chunks from.</summary>
        public static readonly WorkerJob Frame = new(), Entities = new();

        // The main thread waits on building culling within the frame, so workers take its chunks first.
        private static readonly WorkerJob[] Jobs = { Entities, Frame };
        private static readonly SemaphoreSlim Wake = new(0);

        private static Thread[]? _threads;
        private static volatile bool _stopping;

        /// <summary>Starts running <paramref name="body"/> once per chunk index on the workers and returns immediately.</summary>
        /// <param name="job">One of the jobs in <see cref="Jobs"/>; waits for its previous run first.</param>
        /// <param name="chunks">Number of chunk indices, starting at 0.</param>
        /// <param name="body">Called with each chunk index on a worker, or on the caller during <see cref="Wait"/>.</param>
        public static void Begin(WorkerJob job, int chunks, Action<int> body)
        {
            Wait(job);
            Start();
            job.Body = body;
            Volatile.Write(ref job.Remaining, chunks);
            job.Running = true;
            job.Open(chunks);
            if (_batching) _pendingWakes += chunks;
            else Wake.Release(Math.Min(Count, chunks));
        }

        private static bool _batching;
        private static int _pendingWakes;

        /// <summary>Holds back waking the workers until <see cref="EndBatch"/>, so jobs started together cost one wake; each wake is a system call.</summary>
        public static void BeginBatch() => _batching = true;

        public static void EndBatch()
        {
            _batching = false;
            if (_pendingWakes > 0) Wake.Release(Math.Min(Count, _pendingWakes));
            _pendingWakes = 0;
        }

        /// <summary>Runs any of the job's chunks no worker has started, then waits for the rest to finish.</summary>
        public static void Wait(WorkerJob job)
        {
            if (!job.Running) return;
            job.Drain();
            // SpinWait would fall back to Sleep(1), which under Wine can stall for a millisecond or more.
            for (int spins = 0; Volatile.Read(ref job.Remaining) > 0; spins++)
            {
                if (spins < 64) Thread.SpinWait(32);
                else Thread.Yield();
            }
            job.Running = false;
        }

        private static void Start()
        {
            if (_threads != null) return;
            _stopping = false;
            var threads = new Thread[Count];
            for (int i = 0; i < threads.Length; i++)
            {
                threads[i] = new Thread(Loop) { IsBackground = true, Name = $"GeosPerformance {i}" };
                threads[i].Start();
            }
            _threads = threads;
        }

        private static void Loop()
        {
            while (true)
            {
                Wake.Wait();
                if (_stopping) return;
                bool ran;
                do
                {
                    ran = false;
                    foreach (var job in Jobs)
                        if (job.Drain())
                        {
                            ran = true;
                            break;
                        }
                } while (ran);
            }
        }

        public static void Stop()
        {
            foreach (var job in Jobs) Wait(job);
            if (_threads == null) return;
            _stopping = true;
            Wake.Release(_threads.Length);
            foreach (var t in _threads) t.Join();
            _threads = null;
        }
    }
}
