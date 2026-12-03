using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace WinCrashDoctor.Stress
{
    /// <summary>
    /// Deterministic CPU workloads. Instability shows up as a wrong result long before a crash
    /// (that is how Prime95 / y-cruncher / OCCT detect it), so every unit of work is compared
    /// against a reference result computed at the start.
    /// </summary>
    internal static class CpuWork
    {
        public const int ScratchWords = 32 * 1024; // 256 KB: stays in L2, keeps the core (not the RAM) busy

        /// <summary>Integer load (xorshift + multiply over a table; its size picks L2, L3 or RAM). s.Length must be a power of two.</summary>
        public static ulong Int(ulong[] s, int rounds, ulong seed)
        {
            ulong x = seed | 1;
            for (int i = 0; i < s.Length; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; s[i] = x; }
            int mask = s.Length - 1;
            for (int r = 0; r < rounds; r++)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                    ulong v = s[(int)(x & (ulong)mask)];
                    s[i] = (s[i] * 0x9E3779B97F4A7C15UL) ^ (v >> 3) ^ x;
                }
            }
            ulong h = x;
            for (int i = 0; i < s.Length; i += 61) h = (h ^ s[i]) * 0x100000001B3UL;
            return h;
        }

        /// <summary>
        /// Floating-point SIMD load (AVX2 when Vector&lt;T&gt; is hardware accelerated): eight independent
        /// logistic-map chains. The map is chaotic, so one wrong bit grows instead of fading away.
        /// </summary>
        public static ulong Vec(int iters, ulong seed)
        {
            int w = Vector<double>.Count;
            var a = new double[w];
            Vector<double> v0 = Start(a, seed, 0), v1 = Start(a, seed, 1), v2 = Start(a, seed, 2), v3 = Start(a, seed, 3),
                           v4 = Start(a, seed, 4), v5 = Start(a, seed, 5), v6 = Start(a, seed, 6), v7 = Start(a, seed, 7);
            var r = new Vector<double>(3.99);
            var one = Vector<double>.One;
            for (int i = 0; i < iters; i++)
            {
                v0 = r * v0 * (one - v0); v1 = r * v1 * (one - v1);
                v2 = r * v2 * (one - v2); v3 = r * v3 * (one - v3);
                v4 = r * v4 * (one - v4); v5 = r * v5 * (one - v5);
                v6 = r * v6 * (one - v6); v7 = r * v7 * (one - v7);
            }
            ulong h = 0xCBF29CE484222325UL;
            h = Fold(h, v0, w); h = Fold(h, v1, w); h = Fold(h, v2, w); h = Fold(h, v3, w);
            h = Fold(h, v4, w); h = Fold(h, v5, w); h = Fold(h, v6, w); h = Fold(h, v7, w);
            return h;
        }

        /// <summary>
        /// "Extreme" SIMD load: twelve chains, each step a multiply-add pair on both the logistic map and a second
        /// chaotic map (more floating-point work per cycle, more power, more heat than <see cref="Vec"/>).
        /// </summary>
        public static ulong VecHeavy(int iters, ulong seed)
        {
            int w = Vector<double>.Count;
            var a = new double[w];
            Vector<double> v0 = Start(a, seed, 0), v1 = Start(a, seed, 1), v2 = Start(a, seed, 2), v3 = Start(a, seed, 3),
                           v4 = Start(a, seed, 4), v5 = Start(a, seed, 5), u0 = Start(a, seed, 6), u1 = Start(a, seed, 7),
                           u2 = Start(a, seed, 8), u3 = Start(a, seed, 9), u4 = Start(a, seed, 10), u5 = Start(a, seed, 11);
            var r = new Vector<double>(3.99);
            var q = new Vector<double>(3.97);
            var one = Vector<double>.One;
            for (int i = 0; i < iters; i++)
            {
                v0 = r * v0 * (one - v0); u0 = q * u0 * (one - u0);
                v1 = r * v1 * (one - v1); u1 = q * u1 * (one - u1);
                v2 = r * v2 * (one - v2); u2 = q * u2 * (one - u2);
                v3 = r * v3 * (one - v3); u3 = q * u3 * (one - u3);
                v4 = r * v4 * (one - v4); u4 = q * u4 * (one - u4);
                v5 = r * v5 * (one - v5); u5 = q * u5 * (one - u5);
            }
            ulong h = 0x84222325CBF29CE4UL;
            h = Fold(h, v0, w); h = Fold(h, v1, w); h = Fold(h, v2, w); h = Fold(h, v3, w); h = Fold(h, v4, w); h = Fold(h, v5, w);
            h = Fold(h, u0, w); h = Fold(h, u1, w); h = Fold(h, u2, w); h = Fold(h, u3, w); h = Fold(h, u4, w); h = Fold(h, u5, w);
            return h;
        }

        private static Vector<double> Start(double[] a, ulong seed, int chain)
        {
            for (int j = 0; j < a.Length; j++)
            {
                ulong z = Mix(seed + (ulong)(chain * 64 + j));
                a[j] = 0.1 + 0.8 * ((z >> 11) * (1.0 / 9007199254740992.0));
            }
            return new Vector<double>(a);
        }

        private static ulong Fold(ulong h, Vector<double> v, int w)
        {
            for (int j = 0; j < w; j++) h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(v[j])) * 0x100000001B3UL;
            return h;
        }

        public static ulong Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public static bool SimdAccelerated { get { return Vector.IsHardwareAccelerated; } }

        /// <summary>"AVX2 (256 bits)", "SSE (128 bits)" or a scalar fallback.</summary>
        public static string SimdLabel
        {
            get
            {
                if (!Vector.IsHardwareAccelerated) return Localizer.S("cpu_stress.no_simd");
                int bits = Vector<byte>.Count * 8;
                return (bits >= 256 ? "AVX2" : "SSE") + " (" + bits + " bits)";
            }
        }

        /// <summary>Largest power of two ≤ v (at least 1024).</summary>
        public static int Pow2Floor(long v)
        {
            long p = 1024;
            while (p * 2 <= v && p < (1L << 30)) p *= 2;
            return (int)p;
        }

        /// <summary>Per-thread table size (64-bit words) of a data set for <paramref name="threads"/> threads.</summary>
        public static int WordsFor(CpuDataSet ds, int threads)
        {
            threads = Math.Max(1, threads);
            switch (ds)
            {
                case CpuDataSet.Medium:
                {
                    // Together the threads overflow the L3 by about 2x: the shared cache and the ring / fabric work hard.
                    long bytes = Math.Max(1L << 20, Math.Min(16L << 20, Topology.L3 * 2 / threads));
                    return Pow2Floor(bytes / 8);
                }
                case CpuDataSet.Large:
                {
                    // 64 MB per thread (far beyond every cache), never more than half of the free memory in total.
                    ulong avail = Native.AvailablePhys();
                    long cap = avail > 0 ? (long)(avail / 2) / threads : (64L << 20);
                    return Pow2Floor(Math.Max(1L << 20, Math.Min(64L << 20, cap)) / 8);
                }
                default:
                    return ScratchWords;
            }
        }
    }

    /// <summary>Calibrated work sizes and the reference results every thread must reproduce.</summary>
    internal sealed class CpuCalib
    {
        public int Rounds, Iters, HeavyIters, Words;
        public ulong Seed = 0x5DEECE66DUL, GoldInt, GoldVec, GoldHeavy;
        public bool Consistent = true;

        /// <summary>Sizes one unit of each workload to about <paramref name="targetMs"/> and records its reference result (twice).</summary>
        public static CpuCalib Make(int targetMs, int words = CpuWork.ScratchWords, ulong seed = 0x5DEECE66DUL)
        {
            var c = new CpuCalib { Words = words, Seed = seed };
            var s = new ulong[words];
            var sw = Stopwatch.StartNew();
            CpuWork.Int(s, 2, c.Seed);
            double perRound = Math.Max(0.05, sw.Elapsed.TotalMilliseconds / 2.0);
            c.Rounds = Math.Max(1, (int)(targetMs / perRound));

            sw.Restart();
            CpuWork.Vec(20000, c.Seed);
            double perIter = Math.Max(1e-6, sw.Elapsed.TotalMilliseconds / 20000.0);
            c.Iters = Math.Max(20000, (int)(targetMs / perIter));

            sw.Restart();
            CpuWork.VecHeavy(20000, c.Seed);
            double perHeavy = Math.Max(1e-6, sw.Elapsed.TotalMilliseconds / 20000.0);
            c.HeavyIters = Math.Max(20000, (int)(targetMs / perHeavy));

            c.GoldInt = CpuWork.Int(s, c.Rounds, c.Seed);
            c.GoldVec = CpuWork.Vec(c.Iters, c.Seed);
            c.GoldHeavy = CpuWork.VecHeavy(c.HeavyIters, c.Seed);
            c.Consistent = CpuWork.Int(s, c.Rounds, c.Seed) == c.GoldInt && CpuWork.Vec(c.Iters, c.Seed) == c.GoldVec
                           && CpuWork.VecHeavy(c.HeavyIters, c.Seed) == c.GoldHeavy;
            return c;
        }
    }

    /// <summary>All-core load (optionally gated on/off for load transients), with result verification.</summary>
    internal sealed class CpuLoadPool : IDisposable
    {
        private readonly Thread[] _threads;
        private volatile CpuCalib _calib;
        private readonly CpuInstr _instr;
        private readonly bool _heavy;
        private readonly int[] _pins;
        private volatile bool _quit;
        public volatile bool On = true;
        /// <summary>Paused workers (used while the operands change).</summary>
        public volatile bool Paused;
        public long Units;
        public int Errors;
        public int FirstErrorCpu = -1;
        public string FirstErrorWork;
        private int _firstErrorClaimed, _firstErrorWritten;
        private int _busy;
        /// <summary>Errors per logical processor (index = logical processor number).</summary>
        public readonly int[] ErrorsByCpu = new int[64];

        /// <param name="pins">Logical processor of each thread (null = not pinned, Windows schedules them).</param>
        public CpuLoadPool(int threads, CpuCalib calib, CpuInstr instr = CpuInstr.Mixed, bool heavy = false, int[] pins = null,
                           ThreadPriority priority = ThreadPriority.BelowNormal)
        {
            _calib = calib;
            _instr = instr;
            _heavy = heavy;
            _pins = pins;
            _threads = new Thread[threads];
            for (int t = 0; t < threads; t++)
            {
                int idx = t;
                _threads[t] = new Thread(() => Worker(idx)) { IsBackground = true, Priority = priority, Name = "df-cpu-" + idx };
                _threads[t].Start();
            }
        }

        /// <summary>Switches every worker to new operands (Variable load): workers pause, swap, resume.</summary>
        public void SetCalib(CpuCalib c)
        {
            Paused = true;
            SpinWait.SpinUntil(() => Volatile.Read(ref _busy) == 0, 30000);
            _calib = c;
            Paused = false;
        }

        private void Worker(int idx)
        {
            bool pinned = _pins != null && idx < _pins.Length && _pins[idx] >= 0;
            if (pinned) { Thread.BeginThreadAffinity(); Native.PinCurrentThread(_pins[idx]); }
            try
            {
                ulong[] s = null;
                bool integer = _instr == CpuInstr.Integer || (_instr == CpuInstr.Mixed && (idx & 1) == 0);
                while (!_quit)
                {
                    if (!On || Paused) { Thread.Sleep(3); continue; }
                    Interlocked.Increment(ref _busy);
                    try
                    {
                        if (Paused) continue;
                        CpuCalib c = _calib;
                        bool ok;
                        if (integer)
                        {
                            if (s == null || s.Length != c.Words) s = new ulong[c.Words];
                            ok = CpuWork.Int(s, c.Rounds, c.Seed) == c.GoldInt;
                        }
                        else if (_heavy) ok = CpuWork.VecHeavy(c.HeavyIters, c.Seed) == c.GoldHeavy;
                        else ok = CpuWork.Vec(c.Iters, c.Seed) == c.GoldVec;
                        if (StressFaults.Take(ref StressFaults.Cpu)) ok = false;
                        if (!ok)
                        {
                            int cpu = Native.GetCurrentProcessorNumber();
                            if (cpu >= 0 && cpu < 64) Interlocked.Increment(ref ErrorsByCpu[cpu]);
                            // The first-error fields are written BEFORE Errors becomes non-zero (readers only look at them
                            // once Errors > 0, so the report never shows -1 / null).
                            if (Interlocked.CompareExchange(ref _firstErrorClaimed, 1, 0) == 0)
                            {
                                FirstErrorCpu = cpu;
                                FirstErrorWork = integer ? Localizer.S("cpu_stress.integer") : CpuWork.SimdLabel;
                                Volatile.Write(ref _firstErrorWritten, 1);
                            }
                            else
                                SpinWait.SpinUntil(() => Volatile.Read(ref _firstErrorWritten) != 0, 1000);
                            Interlocked.Increment(ref Errors); // full fence: the fields above are visible first
                        }
                        if (_instr == CpuInstr.Mixed) integer = !integer;
                        Interlocked.Increment(ref Units);
                    }
                    finally { Interlocked.Decrement(ref _busy); }
                }
            }
            finally
            {
                if (pinned) { Native.PinCurrentThread(-1); Thread.EndThreadAffinity(); }
            }
        }

        public void Dispose()
        {
            _quit = true;
            foreach (var t in _threads) t.Join(10000);
        }
    }

    internal static class CpuStress
    {
        /// <summary>
        /// Every logical processor (or a fixed number of threads) loaded with verified work, with the options of the
        /// stage: data set (cache / RAM), Normal or Extreme, steady or variable operands, instruction set.
        /// </summary>
        public static StressStageResult RunAllCore(StageContext ctx)
        {
            StressOptions o = ctx.Opt;
            bool fixedThreads = o.CpuThreadMode == CpuThreadMode.Fixed;
            int threads = fixedThreads ? (o.CpuThreads > 0 ? o.CpuThreads : StressPlanner.PhysicalCores) : Environment.ProcessorCount;
            threads = Math.Max(1, Math.Min(threads, 1024));
            bool extreme = o.CpuMode == CpuMode.Extreme;
            CpuInstr instr = extreme && o.CpuInstr == CpuInstr.Mixed ? CpuInstr.Simd : o.CpuInstr;
            int words = CpuWork.WordsFor(o.CpuDataSet, threads);
            int[] pins = null;
            if (!fixedThreads && Environment.ProcessorCount <= 64)
                pins = Enumerable.Range(0, threads).ToArray(); // one thread per logical processor: errors name their core

            ctx.Publish(StressText.Calibrating, CpuTiles(ctx, 0, 0, 0, threads), double.NaN, double.NaN);
            ulong seed = 0x5DEECE66DUL;
            var calib = CpuCalib.Make(120, words, seed);
            if (!calib.Consistent)
                return StressAdvice.CpuFailed(ctx, -1, StressText.CpuInconsistent);

            string work = WorkLabel(instr, extreme);
            string dataLabel = StressText.DataSetLabel(o.CpuDataSet, words * 8L * threads);
            // Variable load: new operands every cycle (about 4 per stage, between 1 and 10 minutes).
            double cycleSec = o.CpuLoad == CpuLoadType.Variable ? Math.Max(60, Math.Min(600, ctx.Stage.DurationSec / 4.0)) : double.MaxValue;
            int cycle = 1;
            var cycleWatch = Stopwatch.StartNew();
            int peak = 0;
            bool keepGoing = !ctx.Settings.StopOnError;
            using (var pool = new CpuLoadPool(threads, calib, instr, extreme, pins, extreme ? ThreadPriority.Normal : ThreadPriority.BelowNormal))
            {
                while (!ctx.ShouldStop && (pool.Errors == 0 || keepGoing))
                {
                    ctx.Sleep(1000);
                    if (cycleWatch.Elapsed.TotalSeconds >= cycleSec && !ctx.ShouldStop)
                    {
                        cycleWatch.Restart();
                        cycle++;
                        seed = CpuWork.Mix(seed + (ulong)cycle);
                        ctx.Log(Localizer.F("cpu_stress.new_operands_cycle", cycle));
                        CpuCalib next = CpuCalib.Make(120, words, seed);
                        if (!next.Consistent) return StressAdvice.CpuFailed(ctx, -1, StressText.CpuInconsistent);
                        pool.SetCalib(next);
                    }
                    int mhz = ctx.Cpu.TotalMhz();
                    if (mhz > peak) peak = mhz;
                    int errs = Volatile.Read(ref pool.Errors);
                    ctx.Publish(work + " · " + dataLabel + " · " + threads + " threads" + (cycle > 1 ? " · " + Localizer.F("cpu_stress.cycle_n", cycle) : ""),
                        CpuTiles(ctx, mhz, peak, Interlocked.Read(ref pool.Units), threads, errs), mhz > 0 ? mhz : double.NaN, ctx.CpuTempValue,
                        Localizer.S("cpu_stress.violet_average_effective_clock_mhz_amber"));
                }
                if (pool.Errors > 0)
                {
                    var byCore = new List<string>();
                    for (int l = 0; l < 64; l++)
                    {
                        int n = Volatile.Read(ref pool.ErrorsByCpu[l]);
                        if (n == 0) continue;
                        int core = Topology.CoreOf(l);
                        byCore.Add(Localizer.Ref("cpu_stress.errors_on_core", n, core >= 0 ? core.ToString() : "?", l));
                    }
                    return StressAdvice.CpuFailedCounted(ctx, pool.FirstErrorCpu, pool.FirstErrorWork, pool.Errors, pins != null ? byCore : null);
                }
                return StressAdvice.Passed(ctx, string.Format(Localizer.S("cpu_stress.0_n0_verified_computations_on_threads"),
                    Interlocked.Read(ref pool.Units), threads, Mhz(peak)) + ctx.CpuTempSummary);
            }
        }

        private static string WorkLabel(CpuInstr instr, bool extreme)
        {
            string simd = CpuWork.SimdLabel + (extreme ? " · " + Localizer.S("stress_opt.mode_extreme") : "");
            if (instr == CpuInstr.Integer) return Localizer.S("cpu_stress.integer");
            if (instr == CpuInstr.Simd) return simd;
            return Localizer.S("cpu_stress.all_cores_integer") + simd;
        }

        /// <summary>
        /// One physical core at a time (CoreCycler method), with one thread or both SMT siblings, on all cores or only
        /// the P-cores / E-cores: light integer load first (highest boost, where Curve Optimizer / undervolt errors
        /// show), then SIMD. All cores are tested even after a failure, so the result lists every weak core.
        /// </summary>
        public static StressStageResult RunPerCore(StageContext ctx)
        {
            StressOptions o = ctx.Opt;
            ctx.Publish(StressText.Calibrating, CoreTiles(ctx, 0, 0, 0, 0, 0, 0), double.NaN, double.NaN);
            var calib = CpuCalib.Make(80);
            if (!calib.Consistent)
                return StressAdvice.CpuFailed(ctx, -1, StressText.CpuInconsistent);

            List<CoreInfo> cores = Topology.Select(o.CoreSet);
            var bad = new List<int>();
            long units = 0;
            int perCore = Math.Max(5, ctx.Stage.PerCoreSec);
            CpuInstr instr = o.CoreInstr;

            for (int c = 0; c < cores.Count && !ctx.UserStopped && !ctx.Abort; c++)
            {
                CoreInfo core = cores[c];
                List<int> logicals = o.ThreadsPerCore >= 2 ? core.Logicals.Take(2).ToList() : core.Logicals.Take(1).ToList();
                int failedFlag = 0;
                var sw = Stopwatch.StartNew();
                string phase = "";
                var workers = new List<Thread>();
                foreach (int logical in logicals)
                {
                    int lp = logical;
                    var worker = new Thread(() =>
                    {
                        Thread.BeginThreadAffinity();
                        Native.PinCurrentThread(lp);
                        var s = new ulong[CpuWork.ScratchWords];
                        try
                        {
                            while (!ctx.UserStopped && !ctx.Abort && sw.Elapsed.TotalSeconds < perCore && Volatile.Read(ref failedFlag) == 0)
                            {
                                bool light = instr == CpuInstr.Integer || (instr == CpuInstr.Mixed && sw.Elapsed.TotalSeconds < perCore * 0.6);
                                phase = light ? "light" : "simd";
                                bool ok = light
                                    ? CpuWork.Int(s, calib.Rounds, calib.Seed) == calib.GoldInt
                                    : CpuWork.Vec(calib.Iters, calib.Seed) == calib.GoldVec;
                                if (StressFaults.Take(ref StressFaults.Cpu)) ok = false;
                                Interlocked.Increment(ref units);
                                if (!ok) { Interlocked.Exchange(ref failedFlag, 1); break; }
                            }
                        }
                        finally
                        {
                            Native.PinCurrentThread(-1);
                            Thread.EndThreadAffinity();
                        }
                    }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "df-core-" + core.Index + "-" + lp };
                    worker.Start();
                    workers.Add(worker);
                }

                ctx.Cpu.LogicalMhz(logicals[0]); // primes the per-core counter
                int peak = 0;
                string kind = Topology.Hybrid ? (core.IsPCore ? " (P)" : " (E)") : "";
                while (workers.Any(w => w.IsAlive))
                {
                    workers[0].Join(1000);
                    int mhz = ctx.Cpu.LogicalMhz(logicals[0]);
                    if (mhz > peak) peak = mhz;
                    string load = phase == "simd" ? CpuWork.SimdLabel : Localizer.S("cpu_stress.light_load_integer");
                    ctx.Publish(string.Format(Localizer.S("cpu_stress.core"), core.Index + 1, Topology.Cores.Count, load) + kind
                                + (logicals.Count > 1 ? " · SMT" : ""),
                        CoreTiles(ctx, mhz, peak, c + 1, cores.Count, Interlocked.Read(ref units), bad.Count + (failedFlag != 0 ? 1 : 0)),
                        mhz > 0 ? mhz : double.NaN, ctx.CpuTempValue,
                        Localizer.S("cpu_stress.violet_clock_of_the_core_under"));
                }
                if (failedFlag != 0)
                {
                    bad.Add(core.Index);
                    ctx.LogError(string.Format(Localizer.S("cpu_stress.core_wrong_result"),
                        core.Index, phase == "simd" ? CpuWork.SimdLabel : Localizer.S("cpu_stress.light_load")));
                    if (ctx.Settings.StopOnError) break;
                }
            }

            if (bad.Count > 0) return StressAdvice.CoresFailed(ctx, bad, cores.Count);
            return StressAdvice.Passed(ctx, string.Format(Localizer.S("cpu_stress.cores_tested_one_by_one_s"),
                cores.Count, perCore, units) + ctx.CpuTempSummary);
        }

        private static StressTile[] CpuTiles(StageContext ctx, int mhz, int peak, long units, int threads, int errors = 0)
        {
            return new[]
            {
                StressTile.Make(StressText.EffectiveClock, Mhz(mhz), StressText.Max + " " + Mhz(peak)),
                ctx.CpuTempTile(),
                StressTile.Make(StressText.Verified, units.ToString("N0"), errors == 0 ? StressText.NoMismatch : Localizer.F("cpu_stress.n_wrong_results", errors), errors == 0 ? 0 : 2),
                ctx.ErrorTile(errors)
            };
        }

        private static StressTile[] CoreTiles(StageContext ctx, int mhz, int peak, int core, int cores, long units, int badCores)
        {
            return new[]
            {
                StressTile.Make(StressText.CoreClock, Mhz(mhz), StressText.Max + " " + Mhz(peak)),
                StressTile.Make(StressText.Core, core > 0 ? core + " / " + cores : "—", StressText.CpuTemp + " " + ctx.CpuTempText),
                StressTile.Make(StressText.Verified, units.ToString("N0"), badCores == 0 ? StressText.NoMismatch : badCores + " " + Localizer.S("cpu_stress.failing_core_s"), badCores == 0 ? 0 : 2),
                ctx.ErrorTile(badCores)
            };
        }

        public static string Mhz(int mhz) { return mhz > 0 ? mhz.ToString("N0") + " MHz" : StressText.NotAvailable; }
    }
}
