using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;

namespace WinCrashDoctor.Stress
{
    /// <summary>
    /// Linpack-like load: dense double-precision matrix multiplication C = A × B on large matrices, the kernel that
    /// makes Linpack one of the hardest CPU / memory controller loads (wide SIMD multiply-adds at full rate, data
    /// streamed from RAM). Results are verified two ways, so a wrong bit cannot pass silently:
    /// - every cycle, Freivalds' check: A·(B·r) must equal C·r for a random vector r (within rounding bounds);
    /// - every cycle after the first, the checksum of all of C must be bit-identical to the first cycle (each row is
    ///   always computed in the same order, by whichever thread, so the result is deterministic).
    /// </summary>
    internal static class LinpackStress
    {
        /// <summary>Self-test cap on the matrix size.</summary>
        internal static int MaxN = 16384;
        private const int KB = 256; // k-block: 256 rows × 8 doubles of B stay in L1 while a 4×8 tile of C accumulates

        public static StressStageResult Run(StageContext ctx)
        {
            StressOptions o = ctx.Opt;
            List<int> pins = o.LinpackAllThreads ? null : Native.FirstLogicalOfEachCore();
            int threads = o.LinpackAllThreads ? Environment.ProcessorCount : Math.Max(1, pins.Count);

            ctx.Publish(StressText.Calibrating, Tiles(ctx, 0, 0, 0, 0, 0), double.NaN, double.NaN);
            int n = PickSize(o.LinpackPercent, threads);
            if (n < 256) return StressAdvice.Skipped(ctx, Localizer.S("ram_stress.not_enough_free_memory_to_test"));

            double[][] a = null, b = null, c = null;
            try
            {
                a = Matrix(n, 0x1234567UL);
                b = Matrix(n, 0x89ABCDEUL);
                c = new double[n][];
                for (int i = 0; i < n; i++) c[i] = new double[n];
            }
            catch (OutOfMemoryException)
            {
                a = b = c = null;
                GC.Collect();
                return StressAdvice.Skipped(ctx, Localizer.S("ram_stress.not_enough_free_memory_to_test"));
            }

            double flopsPerCycle = 2.0 * n * (double)n * n;
            int cycles = 0;
            ulong firstSum = 0;
            double gflops = 0, peakGflops = 0;
            var publishWatch = System.Diagnostics.Stopwatch.StartNew();
            string size = n + " × " + n + " · " + StressText.Gb(3.0 * n * n * 8);
            try
            {
                while (!ctx.ShouldStop)
                {
                    var sw = Stopwatch.StartNew();
                    bool done = Multiply(ctx, a, b, c, n, threads, pins, () =>
                    {
                        double secs = sw.Elapsed.TotalSeconds;
                        ctx.Publish(Localizer.F("linpack.cycle_running", cycles + 1, size),
                            Tiles(ctx, gflops, peakGflops, cycles, n, 0), gflops > 0 ? gflops : double.NaN, ctx.CpuTempValue,
                            Localizer.S("linpack.legend"));
                    });
                    if (!done) break; // stopped mid-cycle: nothing to verify
                    double secs2 = sw.Elapsed.TotalSeconds;
                    gflops = flopsPerCycle / Math.Max(1e-3, secs2) / 1e9;
                    if (gflops > peakGflops) peakGflops = gflops;
                    if (StressFaults.Take(ref StressFaults.Cpu)) c[n / 2][n / 3] += 1.0;

                    int badRow = Freivalds(a, b, c, n, CpuWork.Mix((ulong)cycles + 99));
                    if (badRow >= 0)
                        return StressAdvice.LinpackFailed(ctx, Localizer.Ref("linpack.freivalds_failed", badRow, cycles + 1));
                    ulong sum = Checksum(c, n);
                    if (cycles == 0) firstSum = sum;
                    else if (sum != firstSum)
                        return StressAdvice.LinpackFailed(ctx, Localizer.Ref("linpack.checksum_mismatch", cycles + 1));
                    cycles++;
                    ctx.Log(Localizer.F("linpack.cycle_ok", cycles, gflops.ToString("0.0"), secs2.ToString("0.0")));
                    if (publishWatch.ElapsedMilliseconds >= 1000)
                    {
                        publishWatch.Restart();
                        ctx.Publish(Localizer.F("linpack.cycle_running", cycles + 1, size), Tiles(ctx, gflops, peakGflops, cycles, n, 0),
                            gflops, ctx.CpuTempValue, Localizer.S("linpack.legend"));
                    }
                    for (int i = 0; i < n; i++) Array.Clear(c[i], 0, n);
                }
                if (cycles == 0 && !ctx.UserStopped)
                    return StressAdvice.Passed(ctx, Localizer.F("linpack.no_full_cycle", size));
                return StressAdvice.Passed(ctx, Localizer.F("linpack.passed", cycles, size, peakGflops.ToString("0.0"), threads) + ctx.CpuTempSummary);
            }
            finally
            {
                a = b = c = null;
                GC.Collect();
            }
        }

        /// <summary>
        /// Matrix size: the memory budget (three N×N matrices) and about 90 s per cycle at this machine's speed,
        /// rounded down to a multiple of 64.
        /// </summary>
        private static int PickSize(int percent, int threads)
        {
            ulong avail = Native.AvailablePhys();
            double budget = avail * (percent / 100.0);
            int memN = (int)Math.Sqrt(budget / 24.0);

            // Single-thread rate on a small product, scaled by the thread count (a rough upper bound is enough).
            const int t = 256;
            var ta = Matrix(t, 1); var tb = Matrix(t, 2); var tc = new double[t][];
            for (int i = 0; i < t; i++) tc[i] = new double[t];
            Kernel(ta, tb, tc, t, 0, t); // warm-up (JIT)
            var sw = Stopwatch.StartNew();
            Kernel(ta, tb, tc, t, 0, t);
            double rate = 2.0 * t * t * t / Math.Max(1e-6, sw.Elapsed.TotalSeconds) * Math.Max(1, threads) * 0.7;
            int timeN = (int)Math.Pow(rate * 90.0 / 2.0, 1.0 / 3.0);

            int n = Math.Min(Math.Min(memN, timeN), MaxN);
            return n - n % 64;
        }

        private static double[][] Matrix(int n, ulong seed)
        {
            var m = new double[n][];
            for (int i = 0; i < n; i++)
            {
                var row = new double[n];
                ulong x = CpuWork.Mix(seed + (ulong)i) | 1;
                for (int j = 0; j < n; j++)
                {
                    x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                    row[j] = ((x >> 11) * (1.0 / 9007199254740992.0)) * 2.0 - 1.0; // [-1, 1)
                }
                m[i] = row;
            }
            return m;
        }

        /// <summary>One full product on all threads (rows dealt in groups of 4). False when stopped before the end.</summary>
        private static bool Multiply(StageContext ctx, double[][] a, double[][] b, double[][] c, int n, int threads, List<int> pins, Action progress)
        {
            int groups = n / 4;
            int next = -1;
            var workers = new Thread[threads];
            for (int t = 0; t < threads; t++)
            {
                int ti = t;
                workers[t] = new Thread(() =>
                {
                    bool pinned = pins != null && ti < pins.Count;
                    if (pinned) { Thread.BeginThreadAffinity(); Native.PinCurrentThread(pins[ti]); }
                    try
                    {
                        // Each thread takes 16 rows at a time; rows are independent, so any order gives the same bits.
                        int g;
                        while (!ctx.UserStopped && !ctx.Abort && (g = Interlocked.Add(ref next, 4) - 3) < groups)
                        {
                            int r0 = g * 4, r1 = Math.Min(n, r0 + 16);
                            Kernel(a, b, c, n, r0, r1);
                        }
                    }
                    finally { if (pinned) { Native.PinCurrentThread(-1); Thread.EndThreadAffinity(); } }
                }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "df-linpack-" + ti };
                workers[t].Start();
            }
            foreach (var w in workers)
                while (!w.Join(1000)) progress();
            return !ctx.UserStopped && !ctx.Abort;
        }

        /// <summary>C[r0..r1) += A[r0..r1) × B, register-blocked 4 rows × 2 vectors, k blocked by <see cref="KB"/>.</summary>
        private static void Kernel(double[][] a, double[][] b, double[][] c, int n, int r0, int r1)
        {
            int w = Vector<double>.Count;
            int step = 2 * w;
            for (int kb = 0; kb < n; kb += KB)
            {
                int ke = Math.Min(n, kb + KB);
                for (int i = r0; i + 3 < r1; i += 4)
                {
                    double[] a0 = a[i], a1 = a[i + 1], a2 = a[i + 2], a3 = a[i + 3];
                    double[] c0 = c[i], c1 = c[i + 1], c2 = c[i + 2], c3 = c[i + 3];
                    for (int j = 0; j + step <= n; j += step)
                    {
                        var x00 = new Vector<double>(c0, j); var x01 = new Vector<double>(c0, j + w);
                        var x10 = new Vector<double>(c1, j); var x11 = new Vector<double>(c1, j + w);
                        var x20 = new Vector<double>(c2, j); var x21 = new Vector<double>(c2, j + w);
                        var x30 = new Vector<double>(c3, j); var x31 = new Vector<double>(c3, j + w);
                        for (int k = kb; k < ke; k++)
                        {
                            double[] bk = b[k];
                            var b0 = new Vector<double>(bk, j);
                            var b1 = new Vector<double>(bk, j + w);
                            var s = new Vector<double>(a0[k]); x00 += s * b0; x01 += s * b1;
                            s = new Vector<double>(a1[k]); x10 += s * b0; x11 += s * b1;
                            s = new Vector<double>(a2[k]); x20 += s * b0; x21 += s * b1;
                            s = new Vector<double>(a3[k]); x30 += s * b0; x31 += s * b1;
                        }
                        x00.CopyTo(c0, j); x01.CopyTo(c0, j + w);
                        x10.CopyTo(c1, j); x11.CopyTo(c1, j + w);
                        x20.CopyTo(c2, j); x21.CopyTo(c2, j + w);
                        x30.CopyTo(c3, j); x31.CopyTo(c3, j + w);
                    }
                }
            }
        }

        /// <summary>Freivalds: compares A·(B·r) with C·r. Returns the first row out of the rounding bound, or -1.</summary>
        private static int Freivalds(double[][] a, double[][] b, double[][] c, int n, ulong seed)
        {
            var r = new double[n];
            ulong x = seed | 1;
            for (int j = 0; j < n; j++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; r[j] = 0.5 + (x >> 11) * (1.0 / 9007199254740992.0); }
            double[] br = MatVec(b, r, n, false), absBr = MatVec(b, r, n, true);
            double[] abr = MatVec(a, br, n, false), bound = MatVec(a, absBr, n, true);
            double[] cr = MatVec(c, r, n, false);
            double tol = 64.0 * n * 1.11e-16;
            for (int i = 0; i < n; i++)
            {
                double diff = Math.Abs(abr[i] - cr[i]);
                if (double.IsNaN(cr[i]) || diff > tol * bound[i] + 1e-300) return i;
            }
            return -1;
        }

        private static double[] MatVec(double[][] m, double[] v, int n, bool abs)
        {
            var res = new double[n];
            System.Threading.Tasks.Parallel.For(0, n, i =>
            {
                double[] row = m[i];
                double s = 0;
                if (abs) for (int j = 0; j < n; j++) s += Math.Abs(row[j]) * v[j];
                else for (int j = 0; j < n; j++) s += row[j] * v[j];
                res[i] = s;
            });
            return res;
        }

        private static ulong Checksum(double[][] c, int n)
        {
            ulong h = 0xCBF29CE484222325UL;
            for (int i = 0; i < n; i++)
            {
                double[] row = c[i];
                for (int j = 0; j < n; j++) h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(row[j])) * 0x100000001B3UL;
            }
            return h;
        }

        private static StressTile[] Tiles(StageContext ctx, double gflops, double peak, int cycles, int n, int errors)
        {
            return new[]
            {
                StressTile.Make("GFLOPS", gflops > 0 ? gflops.ToString("0.0") : "—", StressText.Max + " " + (peak > 0 ? peak.ToString("0.0") : "—")),
                ctx.CpuTempTile(),
                StressTile.Make(Localizer.S("linpack.cycles"), cycles.ToString("N0"), n > 0 ? n + " × " + n : "—"),
                ctx.ErrorTile(errors)
            };
        }
    }
}
