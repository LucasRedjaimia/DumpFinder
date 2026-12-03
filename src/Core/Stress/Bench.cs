using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace WinCrashDoctor.Stress
{
    public enum BenchKind { CpuSingle = 0, CpuMulti = 1, Memory = 2, Latency = 3, Storage = 4 }

    /// <summary>One measured value. <see cref="Id"/> is stable across versions and languages (used to compare runs).</summary>
    public sealed class BenchResult
    {
        public string Id { get; set; }
        public BenchKind Kind { get; set; }
        public double Value { get; set; }
        public string Unit { get; set; }
        public bool LowerIsBetter { get; set; }
    }

    public sealed class BenchRecord
    {
        public DateTime Time { get; set; }
        public string Cpu { get; set; }
        public List<BenchResult> Results { get; set; }
    }

    /// <summary>
    /// Benchmarks, to compare a PC with itself over time (after a BIOS update, a memory overclock, a new cooler…):
    /// CPU single / multi thread (integer and SIMD), memory bandwidth (read, write, copy), latency and read
    /// bandwidth of every cache level and of RAM (pointer chasing), and the storage (sequential and 4K random,
    /// unbuffered, straight to the drive).
    /// </summary>
    public static class Bench
    {
        public sealed class Progress
        {
            public Func<bool> Cancelled = () => false;
            public Action<string> Status = s => { };
        }

        public static List<BenchResult> Run(BenchKind kind, Progress p, string drive = null)
        {
            switch (kind)
            {
                case BenchKind.CpuSingle: return Cpu(p, false);
                case BenchKind.CpuMulti: return Cpu(p, true);
                case BenchKind.Memory: return Memory(p);
                case BenchKind.Latency: return Latency(p);
                default: return Storage(p, drive);
            }
        }

        private static BenchResult R(string id, BenchKind k, double v, string unit, bool lower = false)
        {
            return new BenchResult { Id = id, Kind = k, Value = v, Unit = unit, LowerIsBetter = lower };
        }

        // ==================== CPU ====================
        private static List<BenchResult> Cpu(Progress p, bool multi)
        {
            BenchKind k = multi ? BenchKind.CpuMulti : BenchKind.CpuSingle;
            int threads = multi ? Environment.ProcessorCount : 1;
            var calib = CpuCalib.Make(40);
            var res = new List<BenchResult>();
            p.Status(Localizer.S("bench.cpu_integer"));
            double intOps = RunCpu(p, threads, true, calib, 6);
            if (p.Cancelled()) return res;
            p.Status(Localizer.S("bench.cpu_simd"));
            double vecOps = RunCpu(p, threads, false, calib, 6);
            // Integer: table updates per second (millions). SIMD: double-precision operations per second (billions).
            res.Add(R(multi ? "cpu.multi.int" : "cpu.single.int", k, intOps / 1e6, "Mops/s"));
            res.Add(R(multi ? "cpu.multi.simd" : "cpu.single.simd", k, vecOps / 1e9, "GFLOPS"));
            return res;
        }

        private static double RunCpu(Progress p, int threads, bool integer, CpuCalib calib, int seconds)
        {
            long units = 0;
            var stopAt = Stopwatch.StartNew();
            var workers = new Thread[threads];
            int pinFirst = Topology.Select(CoreSet.PCores)[0].FirstLogical;
            for (int t = 0; t < threads; t++)
            {
                int ti = t;
                workers[t] = new Thread(() =>
                {
                    Thread.BeginThreadAffinity();
                    Native.PinCurrentThread(threads == 1 ? pinFirst : ti);
                    try
                    {
                        var s = new ulong[calib.Words];
                        while (stopAt.Elapsed.TotalSeconds < seconds && !p.Cancelled())
                        {
                            if (integer) CpuWork.Int(s, calib.Rounds, calib.Seed);
                            else CpuWork.Vec(calib.Iters, calib.Seed);
                            Interlocked.Increment(ref units);
                        }
                    }
                    finally { Native.PinCurrentThread(-1); Thread.EndThreadAffinity(); }
                }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "df-bench-" + ti };
                workers[t].Start();
            }
            foreach (var w in workers) w.Join();
            double secs = Math.Max(0.001, stopAt.Elapsed.TotalSeconds);
            // Integer: one unit = rounds × table words updates. SIMD: iters × 8 chains × lanes × 3 operations.
            double perUnit = integer ? (double)calib.Rounds * calib.Words : (double)calib.Iters * 8 * Vector<double>.Count * 3;
            return units * perUnit / secs;
        }

        // ==================== Memory bandwidth ====================
        private static List<BenchResult> Memory(Progress p)
        {
            var res = new List<BenchResult>();
            ulong avail = Native.AvailablePhys();
            long bytes = Math.Min(1L << 30, (long)(avail / 4));
            bytes = Math.Max(64L << 20, bytes - bytes % (64L << 20));
            int threads = Math.Max(1, StressPlanner.PhysicalCores);
            long words = bytes / 8;
            long[] a, b;
            try { a = new long[words / 2]; b = new long[words / 2]; }
            catch (OutOfMemoryException) { return res; }
            for (long i = 0; i < a.Length; i++) { a[i] = i; b[i] = ~i; }

            p.Status(Localizer.S("bench.mem_read"));
            double read = Best(3, () => Parallel(threads, a.Length, (lo, hi) => ReadRange(a, lo, hi)) * 8.0, a.Length * 8.0, p);
            if (p.Cancelled()) return res;
            p.Status(Localizer.S("bench.mem_write"));
            double write = Best(3, () => Parallel(threads, a.Length, (lo, hi) => WriteRange(a, lo, hi)) * 8.0, a.Length * 8.0, p);
            if (p.Cancelled()) return res;
            p.Status(Localizer.S("bench.mem_copy"));
            // Copy moves the bytes twice (read + write), counted like STREAM does.
            double copy = Best(3, () => Parallel(threads, a.Length, (lo, hi) => Array.Copy(a, lo, b, lo, hi - lo)) * 8.0, a.Length * 16.0, p);
            res.Add(R("mem.read", BenchKind.Memory, read, "GB/s"));
            res.Add(R("mem.write", BenchKind.Memory, write, "GB/s"));
            res.Add(R("mem.copy", BenchKind.Memory, copy, "GB/s"));
            return res;
        }

        /// <summary>Best of n runs, in GB/s.</summary>
        private static double Best(int n, Func<double> run, double bytesPerRun, Progress p)
        {
            double best = 0;
            for (int i = 0; i < n && !p.Cancelled(); i++)
            {
                var sw = Stopwatch.StartNew();
                run();
                double gbs = bytesPerRun / Math.Max(1e-6, sw.Elapsed.TotalSeconds) / 1e9;
                if (gbs > best) best = gbs;
            }
            return best;
        }

        private static double Parallel(int threads, long length, Action<int, int> body)
        {
            var workers = new Thread[threads];
            long chunk = (length + threads - 1) / threads;
            for (int t = 0; t < threads; t++)
            {
                int lo = (int)Math.Min(length, t * chunk), hi = (int)Math.Min(length, lo + chunk);
                workers[t] = new Thread(() => body(lo, hi)) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                workers[t].Start();
            }
            foreach (var w in workers) w.Join();
            return length;
        }

        private static long _sink;

        private static void ReadRange(long[] a, int lo, int hi)
        {
            int w = Vector<long>.Count;
            Vector<long> s0 = Vector<long>.Zero, s1 = Vector<long>.Zero, s2 = Vector<long>.Zero, s3 = Vector<long>.Zero;
            int i = lo;
            for (; i + 4 * w <= hi; i += 4 * w)
            {
                s0 += new Vector<long>(a, i); s1 += new Vector<long>(a, i + w);
                s2 += new Vector<long>(a, i + 2 * w); s3 += new Vector<long>(a, i + 3 * w);
            }
            long s = Vector.Dot(s0 + s1 + s2 + s3, Vector<long>.One);
            for (; i < hi; i++) s += a[i];
            Interlocked.Add(ref _sink, s);
        }

        private static void WriteRange(long[] a, int lo, int hi)
        {
            int w = Vector<long>.Count;
            var v = new Vector<long>(0x5A5A5A5A5A5A5A5AL);
            int i = lo;
            for (; i + w <= hi; i += w) v.CopyTo(a, i);
            for (; i < hi; i++) a[i] = 0x5A5A5A5A5A5A5A5AL;
        }

        // ==================== Latency & per-level bandwidth ====================
        private static List<BenchResult> Latency(Progress p)
        {
            var res = new List<BenchResult>();
            var levels = new List<KeyValuePair<string, long>>
            {
                new KeyValuePair<string, long>("l1", Topology.L1 / 2),
                new KeyValuePair<string, long>("l2", Math.Max(Topology.L1 * 2, Topology.L2 / 2))
            };
            if (Topology.HasL3) levels.Add(new KeyValuePair<string, long>("l3", Math.Max(Topology.L2 * 2, Topology.L3 / 2)));
            levels.Add(new KeyValuePair<string, long>("ram", Math.Max(256L << 20, Topology.L3 * 16)));

            int pin = Topology.Select(CoreSet.PCores)[0].FirstLogical;
            foreach (var lv in levels)
            {
                if (p.Cancelled()) break;
                p.Status(Localizer.F("bench.latency_level", lv.Key.ToUpperInvariant(), StressText.Size(lv.Value)));
                double ns = 0, gbs = 0;
                var t = new Thread(() =>
                {
                    Thread.BeginThreadAffinity();
                    Native.PinCurrentThread(pin);
                    try { ns = Chase(lv.Value); gbs = LevelReadBandwidth(lv.Value); }
                    finally { Native.PinCurrentThread(-1); Thread.EndThreadAffinity(); }
                }) { IsBackground = true, Priority = ThreadPriority.Highest };
                t.Start();
                t.Join();
                res.Add(R("lat." + lv.Key, BenchKind.Latency, ns, "ns", true));
                res.Add(R("bw." + lv.Key, BenchKind.Latency, gbs, "GB/s"));
            }
            return res;
        }

        /// <summary>Average time of one dependent load over a random cycle through a buffer of this size (ns).</summary>
        private static double Chase(long bytes)
        {
            const int Line = 64;
            int n = (int)Math.Max(16, bytes / Line);
            int stride = Line / sizeof(int);
            var buf = new int[n * stride];
            // Sattolo's algorithm: one single random cycle through every cache line.
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            var rng = new Random(12345);
            for (int i = n - 1; i > 0; i--) { int j = rng.Next(i); int x = order[i]; order[i] = order[j]; order[j] = x; }
            for (int i = 0; i < n; i++) buf[order[i] * stride] = order[(i + 1) % n] * stride;

            int idx = 0;
            for (int i = 0; i < n; i++) idx = buf[idx]; // warm the level
            long steps = Math.Max(2000000L, n * 4L);
            var sw = Stopwatch.StartNew();
            for (long s = 0; s < steps; s++) idx = buf[idx];
            double ns = sw.Elapsed.TotalMilliseconds * 1e6 / steps;
            _sink += idx;
            return ns;
        }

        /// <summary>One thread reading a buffer of this size again and again (GB/s).</summary>
        private static double LevelReadBandwidth(long bytes)
        {
            var a = new long[Math.Max(1024, bytes / 8)];
            ReadRange(a, 0, a.Length);
            double total = 0;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 400 || total < 64L << 20)
            {
                ReadRange(a, 0, a.Length);
                total += a.Length * 8.0;
            }
            return total / sw.Elapsed.TotalSeconds / 1e9;
        }

        // ==================== Storage ====================
        private const int Page = 4096;

        private static List<BenchResult> Storage(Progress p, string drive)
        {
            var res = new List<BenchResult>();
            drive = StressPlanner.DriveOf(drive);
            long free = 0;
            try { free = new DriveInfo(drive + "\\").AvailableFreeSpace; } catch { }
            long size = free > (8L << 30) ? (1L << 30) : (free > (2L << 30) ? (256L << 20) : 0);
            if (size == 0) return res;
            string folder = DiskStress.TestFolder(drive, true);
            string path = Path.Combine(folder, "dumpfinder_stress_" + Process.GetCurrentProcess().Id + ".bin");
            const int Big = 1 << 20;
            IntPtr buf = Native.AllocAligned(Big);
            try
            {
                using (SafeFileHandle h = Native.CreateFileW(path, Native.GENERIC_READ | Native.GENERIC_WRITE, ShareReadWriteDelete, IntPtr.Zero, Native.CREATE_ALWAYS,
                                                               Native.FILE_FLAG_NO_BUFFERING | Native.FILE_FLAG_WRITE_THROUGH | Native.FILE_FLAG_DELETE_ON_CLOSE, IntPtr.Zero))
                {
                    if (h.IsInvalid) return res;
                    FillRandom(buf, Big);

                    p.Status(Localizer.S("bench.seq_write"));
                    double seqW = Sequential(h, buf, Big, size, true, p);
                    if (p.Cancelled()) return res;
                    p.Status(Localizer.S("bench.seq_read"));
                    double seqR = Sequential(h, buf, Big, size, false, p);
                    if (p.Cancelled()) return res;
                    p.Status(Localizer.S("bench.rnd_read"));
                    double rndR = Random4K(h, buf, size, false, 5, p);
                    if (p.Cancelled()) return res;
                    p.Status(Localizer.S("bench.rnd_write"));
                    double rndW = Random4K(h, buf, size, true, 5, p);
                    if (p.Cancelled()) return res;
                    res.Add(R("disk.seq.write", BenchKind.Storage, seqW, "MB/s"));
                    res.Add(R("disk.seq.read", BenchKind.Storage, seqR, "MB/s"));
                    res.Add(R("disk.4k.read", BenchKind.Storage, rndR, "MB/s"));
                    res.Add(R("disk.4k.write", BenchKind.Storage, rndW, "MB/s"));
                    // Eight threads in parallel (queue depth 8), each with its own handle, while this one keeps the file alive.
                    p.Status(Localizer.S("bench.rnd_read_q8"));
                    double q8 = Random4KParallel(path, size, 8, 5, p);
                    if (q8 > 0) res.Add(R("disk.4k.read.q8", BenchKind.Storage, q8, "MB/s"));
                }
            }
            catch (Exception ex) { Log.Warn(ex); }
            finally
            {
                Native.FreeAligned(buf);
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
            return res;
        }

        private static unsafe void FillRandom(IntPtr buf, int bytes)
        {
            ulong* q = (ulong*)buf;
            ulong x = 0x9E3779B97F4A7C15UL;
            for (int i = 0; i < bytes / 8; i++) { x ^= x << 13; x ^= x >> 7; x ^= x << 17; q[i] = x; }
        }

        private static double Sequential(SafeFileHandle h, IntPtr buf, int block, long size, bool write, Progress p)
        {
            long pos;
            Native.SetFilePointerEx(h, 0, out pos, 0);
            var sw = Stopwatch.StartNew();
            long done = 0;
            while (done < size && !p.Cancelled())
            {
                uint n;
                bool ok = write ? Native.WriteFile(h, buf, (uint)block, out n, IntPtr.Zero) : Native.ReadFile(h, buf, (uint)block, out n, IntPtr.Zero);
                if (!ok || n == 0) break;
                done += n;
            }
            return done / Math.Max(1e-6, sw.Elapsed.TotalSeconds) / (1024.0 * 1024.0);
        }

        private static double Random4K(SafeFileHandle h, IntPtr buf, long size, bool write, int seconds, Progress p)
        {
            long pages = size / Page;
            var rng = new Random(7);
            long ops = 0;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds && !p.Cancelled())
            {
                long page = (long)(rng.NextDouble() * pages);
                long pos;
                Native.SetFilePointerEx(h, page * Page, out pos, 0);
                uint n;
                bool ok = write ? Native.WriteFile(h, buf, Page, out n, IntPtr.Zero) : Native.ReadFile(h, buf, Page, out n, IntPtr.Zero);
                if (!ok) break;
                ops++;
            }
            return ops * (double)Page / Math.Max(1e-6, sw.Elapsed.TotalSeconds) / (1024.0 * 1024.0);
        }

        private const uint ShareReadWriteDelete = 7, OpenExisting = 3;

        private static double Random4KParallel(string path, long size, int threads, int seconds, Progress p)
        {
            long ops = 0;
            var sw = Stopwatch.StartNew();
            var workers = new Thread[threads];
            bool failed = false;
            for (int t = 0; t < threads; t++)
            {
                int seed = 100 + t;
                workers[t] = new Thread(() =>
                {
                    IntPtr b = Native.AllocAligned(Page);
                    try
                    {
                        using (SafeFileHandle h = Native.CreateFileW(path, Native.GENERIC_READ, ShareReadWriteDelete, IntPtr.Zero, OpenExisting, Native.FILE_FLAG_NO_BUFFERING, IntPtr.Zero))
                        {
                            if (h.IsInvalid) { failed = true; return; }
                            var rng = new Random(seed);
                            long pages = size / Page;
                            while (sw.Elapsed.TotalSeconds < seconds && !p.Cancelled())
                            {
                                long pos;
                                Native.SetFilePointerEx(h, (long)(rng.NextDouble() * pages) * Page, out pos, 0);
                                uint n;
                                if (!Native.ReadFile(h, b, Page, out n, IntPtr.Zero)) break;
                                Interlocked.Increment(ref ops);
                            }
                        }
                    }
                    finally { Native.FreeAligned(b); }
                }) { IsBackground = true };
                workers[t].Start();
            }
            foreach (var w in workers) w.Join();
            if (failed && ops == 0) return 0;
            return ops * (double)Page / Math.Max(1e-6, sw.Elapsed.TotalSeconds) / (1024.0 * 1024.0);
        }
    }
}
