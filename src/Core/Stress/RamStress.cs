using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime;
using System.Threading;

namespace WinCrashDoctor.Stress
{
    /// <summary>The memory test blocks (each writes a block, then reads every word back).</summary>
    internal enum RamPattern
    {
        Address = 0,
        MovingInversions = 1,
        Random = 2,
        WalkingOnes = 3,
        WalkingZeros = 4,
        Checkerboard = 5,
        DoubleFlip = 6,
        MirrorMove = 7,
        Arithmetic = 8,
        BlindWrite = 9
    }

    /// <summary>Pattern sequences of the presets.</summary>
    internal static class RamPatterns
    {
        public static RamPattern[] For(RamPreset p)
        {
            switch (p)
            {
                case RamPreset.Extreme:
                    return new[] { RamPattern.Random, RamPattern.MovingInversions, RamPattern.DoubleFlip, RamPattern.MirrorMove,
                                   RamPattern.Arithmetic, RamPattern.MovingInversions, RamPattern.Random, RamPattern.Checkerboard };
                case RamPreset.Walking:
                    return new[] { RamPattern.WalkingOnes, RamPattern.WalkingZeros, RamPattern.Checkerboard };
                case RamPreset.Heat:
                    return new[] { RamPattern.BlindWrite, RamPattern.Random, RamPattern.BlindWrite, RamPattern.Arithmetic };
                default: // Standard, Spike, BitFade (bit fade has its own loop, this is only its fallback)
                    return new[] { RamPattern.Address, RamPattern.MovingInversions, RamPattern.Random, RamPattern.WalkingOnes, RamPattern.Checkerboard };
            }
        }

        public static string Name(RamPattern k)
        {
            switch (k)
            {
                case RamPattern.Address: return Localizer.S("ram_stress.address_derived_value");
                case RamPattern.MovingInversions: return Localizer.S("ram_stress.moving_inversions");
                case RamPattern.Random: return Localizer.S("ram_stress.pseudo_random_stream");
                case RamPattern.WalkingOnes: return Localizer.S("ram_stress.walking_ones");
                case RamPattern.WalkingZeros: return Localizer.S("ram_stress.walking_zeros");
                case RamPattern.Checkerboard: return Localizer.S("ram_stress.checkerboard");
                case RamPattern.DoubleFlip: return Localizer.S("ram_stress.double_flip");
                case RamPattern.MirrorMove: return Localizer.S("ram_stress.mirror_move");
                case RamPattern.Arithmetic: return Localizer.S("ram_stress.arithmetic");
                default: return Localizer.S("ram_stress.blind_write");
            }
        }

        /// <summary>How many times one block is swept (writes + reads) by a pattern, for the coverage figure.</summary>
        public static int Sweeps(RamPattern k)
        {
            switch (k)
            {
                case RamPattern.MovingInversions:
                case RamPattern.Checkerboard: return 2;
                case RamPattern.DoubleFlip:
                case RamPattern.MirrorMove: return 3;
                default: return 1;
            }
        }
    }

    /// <summary>
    /// System memory test over most of the free RAM (not a cache-sized buffer): a sequence of pattern blocks chosen by
    /// the preset, every word read back and compared. Coverage is reported the way Karhu / TestMem5 users read it
    /// (100 % = all tested memory verified once). Also drives the CPU + RAM stage (with an all-core CPU load beside it).
    /// </summary>
    internal static class RamStress
    {
        private const int ChunkWords = 16 * 1024 * 1024; // 128 MB per block
        private const long ChunkBytes = ChunkWords * 8L;
        /// <summary>Self-test cap; unlimited in normal use.</summary>
        internal static long MaxTestBytes = long.MaxValue;

        private sealed class Failure
        {
            public long WordOffset;
            public ulong Expected, Actual;
            public string Pattern;
        }

        public static StressStageResult Run(StageContext ctx)
        {
            StressOptions o = ctx.Opt;
            bool withCpu = ctx.Stage.Kind == StressStageKind.CpuRam;
            int logical = Environment.ProcessorCount;
            int ramThreads = o.RamThreads > 0 ? o.RamThreads : Math.Min(logical, 16);
            int cpuThreads = 0;
            if (withCpu)
            {
                ramThreads = o.RamThreads > 0 ? o.RamThreads : Math.Max(2, Math.Min(8, logical / 2));
                cpuThreads = Math.Max(1, logical - ramThreads);
            }

            ulong total = Native.TotalPhys();
            ulong reserve = Math.Max(1536UL << 20, total / 16); // what Windows keeps for itself
            ulong avail = Native.AvailablePhys();
            double share = o.RamPercent / 100.0 * (withCpu ? 0.95 : 1.0);
            ulong target = avail > reserve ? (ulong)((avail - reserve) * share) : 0;
            if (!Environment.Is64BitProcess) target = Math.Min(target, 1UL << 30);
            target = Math.Min(target, (ulong)MaxTestBytes);

            var chunks = new List<ulong[]>();
            GCLatencyMode oldMode = GCSettings.LatencyMode;
            Failure fail = null;
            long verifiedBytes = 0;
            int passes = 0;
            CpuLoadPool pool = null;
            try
            {
                GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;

                // 1) Allocate block by block, writing each one at once so the memory is really committed,
                //    and stop before Windows would start paging.
                var tick = Stopwatch.StartNew();
                while ((ulong)(chunks.Count + 1) * (ulong)ChunkBytes <= target && !ctx.ShouldStop)
                {
                    ulong[] c;
                    try { c = new ulong[ChunkWords]; }
                    catch (OutOfMemoryException) { break; }
                    FillAddr(c, (long)chunks.Count * ChunkWords, 0x9E3779B97F4A7C15UL);
                    chunks.Add(c);
                    if (Native.AvailablePhys() < reserve) { chunks.RemoveAt(chunks.Count - 1); break; }
                    if (tick.ElapsedMilliseconds >= 500)
                    {
                        tick.Restart();
                        ctx.Publish(Localizer.S("ram_stress.reserving_memory") + StressText.Gb(chunks.Count * (double)ChunkBytes),
                            Tiles(ctx, chunks.Count * ChunkBytes, total, 0, 0, 0, null), double.NaN, double.NaN);
                    }
                }
                if (chunks.Count == 0)
                    return StressAdvice.Skipped(ctx, Localizer.S("ram_stress.not_enough_free_memory_to_test"));

                long testedBytes = chunks.Count * ChunkBytes;

                if (withCpu)
                {
                    ctx.Publish(StressText.Calibrating, Tiles(ctx, testedBytes, total, 0, 0, 0, null), double.NaN, double.NaN);
                    var calib = CpuCalib.Make(100);
                    if (!calib.Consistent) return StressAdvice.CpuFailed(ctx, -1, StressText.CpuInconsistent);
                    pool = new CpuLoadPool(cpuThreads, calib);
                }

                if (o.RamPreset == RamPreset.BitFade)
                    return BitFade(ctx, chunks, testedBytes, total, pool);

                RamPattern[] seq = RamPatterns.For(o.RamPreset);
                bool spike = o.RamPreset == RamPreset.Spike;
                var gate = new ManualResetEventSlim(true); // Spike: closed during the idle half-periods

                // 2) Worker threads, each owning a share of the blocks.
                int threads = Math.Max(1, Math.Min(ramThreads, chunks.Count));
                var stop = new ManualResetEventSlim(false);
                int curPattern = (int)seq[0];
                var workers = new Thread[threads];
                int[] passByThread = new int[threads];
                for (int t = 0; t < threads; t++)
                {
                    int ti = t;
                    workers[t] = new Thread(() =>
                    {
                        int pass = 0;
                        while (!stop.IsSet && fail == null)
                        {
                            RamPattern kind = seq[pass % seq.Length];
                            curPattern = (int)kind;
                            ulong seed = CpuWork.Mix((ulong)pass * 0x2545F4914F6CDD1DUL + 1);
                            for (int ci = ti; ci < chunks.Count && !stop.IsSet && fail == null; ci += threads)
                            {
                                if (spike) gate.Wait(500);
                                Failure f = TestChunk(chunks[ci], (long)ci * ChunkWords, kind, seed, pass, stop);
                                if (f != null) { f.Pattern = RamPatterns.Name(kind); Interlocked.CompareExchange(ref fail, f, null); break; }
                                Interlocked.Add(ref verifiedBytes, ChunkBytes * RamPatterns.Sweeps(kind));
                            }
                            pass++;
                            passByThread[ti] = pass;
                        }
                    }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "df-ram-" + ti };
                    workers[t].Start();
                }

                long lastBytes = 0;
                var sw = Stopwatch.StartNew();
                var spikeWatch = Stopwatch.StartNew();
                int[] spikeHalf = { 4000, 2000, 1000, 500 };
                while (!ctx.ShouldStop && fail == null && (pool == null || pool.Errors == 0))
                {
                    if (spike)
                    {
                        // Full load / idle square wave, faster every 20 s: violent swings for the memory controller.
                        for (int k = 0; k < 10 && !ctx.ShouldStop; k++)
                        {
                            long ms = spikeWatch.ElapsedMilliseconds;
                            int half = spikeHalf[(int)(ms / 20000) % spikeHalf.Length];
                            bool on = (ms / half) % 2 == 0;
                            if (on) gate.Set(); else gate.Reset();
                            if (pool != null) pool.On = on;
                            Thread.Sleep(100);
                        }
                    }
                    else ctx.Sleep(1000);
                    long vb = Interlocked.Read(ref verifiedBytes);
                    double gbps = (vb - lastBytes) / Math.Max(0.2, sw.Elapsed.TotalSeconds) / (1024.0 * 1024 * 1024);
                    lastBytes = vb;
                    sw.Restart();
                    passes = int.MaxValue;
                    foreach (int p in passByThread) passes = Math.Min(passes, p);
                    double coverage = vb * 100.0 / testedBytes;
                    string status = string.Format(Localizer.S("ram_stress.pass"), passes + 1, RamPatterns.Name((RamPattern)curPattern))
                                    + (pool != null ? " · CPU " + cpuThreads + " threads" : "");
                    ctx.Publish(status, Tiles(ctx, testedBytes, total, coverage, gbps, 0, pool), gbps, ctx.CpuTempValue,
                        Localizer.S("ram_stress.violet_verification_throughput_gb_s"));
                }
                gate.Set();
                stop.Set();
                foreach (var w in workers) w.Join(15000);

                if (fail != null)
                    return StressAdvice.RamFailed(ctx, fail.WordOffset * 8.0, Popcount(fail.Expected ^ fail.Actual), fail.Pattern);
                if (pool != null && pool.Errors > 0)
                    return StressAdvice.CpuFailed(ctx, pool.FirstErrorCpu, pool.FirstErrorWork);

                double cov = Interlocked.Read(ref verifiedBytes) * 100.0 / testedBytes;
                return StressAdvice.Passed(ctx, string.Format(Localizer.S("ram_stress.tested_ram_coverage"),
                    StressText.Gb(testedBytes), StressText.Gb(total), StressText.CoverageValue(cov)) + (pool != null ? " " + Localizer.F("ram_stress.with_cpu_load", Interlocked.Read(ref pool.Units)) : ""));
            }
            finally
            {
                if (pool != null) pool.Dispose();
                chunks.Clear();
                GCSettings.LatencyMode = oldMode;
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
        }

        /// <summary>
        /// Bit fade: fill everything, leave it untouched for the chosen time (only DRAM refresh keeps the data), then
        /// verify; again with the inverted pattern so every bit is checked in both states.
        /// </summary>
        private static StressStageResult BitFade(StageContext ctx, List<ulong[]> chunks, long testedBytes, ulong total, CpuLoadPool pool)
        {
            int waitSec = Math.Max(10, Math.Min(ctx.Opt.BitFadeMinutes * 60, Math.Max(10, ctx.Stage.DurationSec / 2 - 30)));
            int round = 0;
            long verified = 0;
            while (!ctx.ShouldStop)
            {
                bool inv = (round & 1) == 1;
                ulong seed = CpuWork.Mix((ulong)round + 77);
                for (int ci = 0; ci < chunks.Count && !ctx.ShouldStop; ci++) WriteFade(chunks[ci], (long)ci * ChunkWords, seed, inv);
                var wait = Stopwatch.StartNew();
                while (!ctx.ShouldStop && wait.Elapsed.TotalSeconds < waitSec)
                {
                    ctx.Sleep(1000);
                    int left = (int)(waitSec - wait.Elapsed.TotalSeconds);
                    ctx.Publish(Localizer.F("ram_stress.bit_fade_waiting", Math.Max(0, left), inv ? "1" : "0"),
                        Tiles(ctx, testedBytes, total, verified * 100.0 / testedBytes, 0, 0, pool), double.NaN, double.NaN);
                }
                if (ctx.UserStopped || ctx.Abort) break;
                for (int ci = 0; ci < chunks.Count; ci++)
                {
                    long bad = CheckFade(chunks[ci], (long)ci * ChunkWords, seed, inv);
                    if (bad >= 0)
                    {
                        ulong e = FadeValue((long)ci * ChunkWords + bad, seed, inv);
                        return StressAdvice.RamFailed(ctx, ((long)ci * ChunkWords + bad) * 8.0, Popcount(e ^ chunks[ci][bad]), RamPatterns.Name(RamPattern.Address) + " (bit fade)");
                    }
                    verified += ChunkBytes;
                }
                round++;
                ctx.Log(Localizer.F("ram_stress.bit_fade_round_ok", round));
            }
            if (pool != null && pool.Errors > 0) return StressAdvice.CpuFailed(ctx, pool.FirstErrorCpu, pool.FirstErrorWork);
            return StressAdvice.Passed(ctx, Localizer.F("ram_stress.bit_fade_passed", StressText.Gb(testedBytes), round, waitSec / 60.0));
        }

        private static ulong FadeValue(long word, ulong seed, bool inv)
        {
            ulong v = CpuWork.Mix((ulong)word ^ seed);
            return inv ? ~v : v;
        }

        private static unsafe void WriteFade(ulong[] c, long baseWord, ulong seed, bool inv)
        {
            fixed (ulong* p = c)
                for (long i = 0; i < c.Length; i++) p[i] = FadeValue(baseWord + i, seed, inv);
            if (StressFaults.Take(ref StressFaults.Ram)) c[c.Length / 3] ^= 1UL << 9;
        }

        private static unsafe long CheckFade(ulong[] c, long baseWord, ulong seed, bool inv)
        {
            fixed (ulong* p = c)
                for (long i = 0; i < c.Length; i++) if (p[i] != FadeValue(baseWord + i, seed, inv)) return i;
            return -1;
        }

        private static StressTile[] Tiles(StageContext ctx, long tested, ulong total, double coverage, double gbps, int errors, CpuLoadPool pool)
        {
            return new[]
            {
                StressTile.Make(StressText.Tested, StressText.Gb(tested), Localizer.S("gpu_stress.of") + StressText.Gb(total)),
                StressTile.Make(StressText.Coverage, StressText.CoverageValue(coverage), Localizer.S("ram_stress.coverage_sub")),
                pool != null
                    ? ctx.CpuTempTile()
                    : StressTile.Make(StressText.Throughput, gbps > 0 ? gbps.ToString("N1") + " " + Localizer.S("gpu_stress.gb_s") : "—", Localizer.S("ram_stress.write_verify")),
                ctx.ErrorTile(errors)
            };
        }

        private static unsafe void FillAddr(ulong[] c, long baseWord, ulong seed)
        {
            fixed (ulong* p = c)
            {
                for (long i = 0; i < c.Length; i++) p[i] = CpuWork.Mix((ulong)(baseWord + i) ^ seed);
            }
        }

        private static Failure Bad(long word, ulong expected, ulong actual) { return new Failure { WordOffset = word, Expected = expected, Actual = actual }; }

        /// <summary>Writes then verifies one block with the given pattern. Returns the first mismatch, or null.</summary>
        private static unsafe Failure TestChunk(ulong[] c, long baseWord, RamPattern kind, ulong seed, int pass, ManualResetEventSlim stop)
        {
            int n = c.Length;
            fixed (ulong* p = c)
            {
                switch (kind)
                {
                    case RamPattern.Address: // address-derived values: catches address/decoding faults
                        for (int i = 0; i < n; i++) p[i] = CpuWork.Mix((ulong)(baseWord + i) ^ seed);
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 17;
                        for (int i = 0; i < n; i++)
                        {
                            ulong e = CpuWork.Mix((ulong)(baseWord + i) ^ seed);
                            if (p[i] != e) return Bad(baseWord + i, e, p[i]);
                        }
                        return null;

                    case RamPattern.MovingInversions: // memtest86 style: every bit flipped both ways, ascending then descending
                    {
                        ulong pat = seed, inv = ~seed;
                        for (int i = 0; i < n; i++) p[i] = pat;
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 3;
                        for (int i = 0; i < n; i++)
                        {
                            if (p[i] != pat) return Bad(baseWord + i, pat, p[i]);
                            p[i] = inv;
                        }
                        if (stop.IsSet) return null;
                        for (int i = n - 1; i >= 0; i--)
                        {
                            if (p[i] != inv) return Bad(baseWord + i, inv, p[i]);
                            p[i] = pat;
                        }
                        return null;
                    }

                    case RamPattern.WalkingOnes:
                    case RamPattern.WalkingZeros: // a single 1 (or 0) walks across the 64 data lines, word after word
                    {
                        bool zeros = kind == RamPattern.WalkingZeros;
                        int shift = pass & 63;
                        for (int i = 0; i < n; i++)
                        {
                            ulong v = 1UL << ((i + shift) & 63);
                            p[i] = zeros ? ~v : v;
                        }
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 40;
                        for (int i = 0; i < n; i++)
                        {
                            ulong v = 1UL << ((i + shift) & 63);
                            if (zeros) v = ~v;
                            if (p[i] != v) return Bad(baseWord + i, v, p[i]);
                        }
                        return null;
                    }

                    case RamPattern.Checkerboard: // alternating 1010/0101 between neighbours, then swapped: coupling faults
                    {
                        const ulong A = 0xAAAAAAAAAAAAAAAAUL, B = 0x5555555555555555UL;
                        for (int i = 0; i < n; i++) p[i] = (i & 1) == 0 ? A : B;
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 5;
                        for (int i = 0; i < n; i++)
                        {
                            ulong e = (i & 1) == 0 ? A : B;
                            if (p[i] != e) return Bad(baseWord + i, e, p[i]);
                            p[i] = ~e;
                        }
                        for (int i = 0; i < n; i++)
                        {
                            ulong e = (i & 1) == 0 ? B : A;
                            if (p[i] != e) return Bad(baseWord + i, e, p[i]);
                        }
                        return null;
                    }

                    case RamPattern.DoubleFlip: // random data, every bit inverted twice in place, then compared
                    {
                        ulong x = CpuWork.Mix(seed ^ (ulong)baseWord) | 1;
                        for (int i = 0; i < n; i++) { x ^= x >> 12; x ^= x << 25; x ^= x >> 27; p[i] = x * 0x2545F4914F6CDD1DUL; }
                        for (int i = 0; i < n; i++) p[i] = ~p[i];
                        for (int i = n - 1; i >= 0; i--) p[i] = ~p[i];
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 11;
                        x = CpuWork.Mix(seed ^ (ulong)baseWord) | 1;
                        for (int i = 0; i < n; i++)
                        {
                            x ^= x >> 12; x ^= x << 25; x ^= x >> 27;
                            ulong e = x * 0x2545F4914F6CDD1DUL;
                            if (p[i] != e) return Bad(baseWord + i, e, p[i]);
                        }
                        return null;
                    }

                    case RamPattern.MirrorMove: // values swapped with their mirror (far end of the block) twice: back in place
                    {
                        for (int i = 0; i < n; i++) p[i] = CpuWork.Mix((ulong)(baseWord + i) ^ seed ^ 0xA5A5UL);
                        for (int round = 0; round < 2; round++)
                            for (int i = 0, j = n - 1; i < j; i++, j--) { ulong t = p[i]; p[i] = p[j]; p[j] = t; }
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 23;
                        for (int i = 0; i < n; i++)
                        {
                            ulong e = CpuWork.Mix((ulong)(baseWord + i) ^ seed ^ 0xA5A5UL);
                            if (p[i] != e) return Bad(baseWord + i, e, p[i]);
                        }
                        return null;
                    }

                    case RamPattern.Arithmetic: // TestMem5-like: value from the address and two seeds (multiply, rotate, add)
                    {
                        ulong a = seed | 1, b = CpuWork.Mix(seed);
                        for (int i = 0; i < n; i++) p[i] = Rotl((ulong)(baseWord + i) * a, (i + pass) & 63) + b;
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 61;
                        for (int i = 0; i < n; i++)
                        {
                            ulong e = Rotl((ulong)(baseWord + i) * a, (i + pass) & 63) + b;
                            if (p[i] != e) return Bad(baseWord + i, e, p[i]);
                        }
                        return null;
                    }

                    case RamPattern.BlindWrite: // write-heavy: four full writes (heat, PMIC load), only the last one verified
                    {
                        for (int round = 0; round < 4; round++)
                        {
                            ulong s = seed + (ulong)round;
                            for (int i = 0; i < n; i++) p[i] = (ulong)(baseWord + i) * 0x9E3779B97F4A7C15UL ^ s;
                            if (stop.IsSet) return null;
                        }
                        ulong last = seed + 3;
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 31;
                        for (int i = 0; i < n; i++)
                        {
                            ulong e = (ulong)(baseWord + i) * 0x9E3779B97F4A7C15UL ^ last;
                            if (p[i] != e) return Bad(baseWord + i, e, p[i]);
                        }
                        return null;
                    }

                    default: // pseudo-random stream: data-dependent faults
                    {
                        ulong x = CpuWork.Mix(seed ^ (ulong)baseWord) | 1;
                        for (int i = 0; i < n; i++) { x ^= x >> 12; x ^= x << 25; x ^= x >> 27; p[i] = x * 0x2545F4914F6CDD1DUL; }
                        if (StressFaults.Take(ref StressFaults.Ram)) p[n / 2] ^= 1UL << 7;
                        x = CpuWork.Mix(seed ^ (ulong)baseWord) | 1;
                        for (int i = 0; i < n; i++)
                        {
                            x ^= x >> 12; x ^= x << 25; x ^= x >> 27;
                            ulong e = x * 0x2545F4914F6CDD1DUL;
                            if (p[i] != e) return Bad(baseWord + i, e, p[i]);
                        }
                        return null;
                    }
                }
            }
        }

        private static ulong Rotl(ulong v, int r) { return (v << r) | (v >> ((64 - r) & 63)); }

        private static int Popcount(ulong v) { int c = 0; while (v != 0) { v &= v - 1; c++; } return c; }
    }
}
