using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace WinCrashDoctor.Stress
{
    /// <summary>One physical core: its logical processors (SMT siblings) and its efficiency class.</summary>
    public sealed class CoreInfo
    {
        /// <summary>Physical core number (0-based, in logical-processor order).</summary>
        public int Index;
        public List<int> Logicals = new List<int>();
        /// <summary>Higher = faster core (P-cores on hybrid Intel CPUs). All equal on non-hybrid CPUs.</summary>
        public int EfficiencyClass;
        public bool IsPCore;
        public int FirstLogical { get { return Logicals.Count > 0 ? Logicals[0] : 0; } }
    }

    /// <summary>
    /// CPU topology from GetLogicalProcessorInformationEx: physical cores with their SMT siblings and P/E class,
    /// and the cache sizes (L1d, L2, L3) used to size the cache-resident workloads and the latency benchmark.
    /// Processor group 0 only (up to 64 logical processors), like the rest of the stress engine.
    /// </summary>
    public static class Topology
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint returnedLength);

        private const int RelationProcessorCore = 0, RelationCache = 2, RelationAll = 0xFFFF;

        private static readonly object Lock = new object();
        private static List<CoreInfo> _cores;
        private static long _l1, _l2, _l3;
        private static bool _hybrid;

        public static List<CoreInfo> Cores { get { Load(); return _cores; } }
        public static bool Hybrid { get { Load(); return _hybrid; } }
        /// <summary>Per-core L1 data cache in bytes (32 KB when unknown).</summary>
        public static long L1 { get { Load(); return _l1 > 0 ? _l1 : 32 * 1024; } }
        /// <summary>Per-core L2 in bytes (512 KB when unknown).</summary>
        public static long L2 { get { Load(); return _l2 > 0 ? _l2 : 512 * 1024; } }
        /// <summary>Largest L3 slice in bytes (8 MB when unknown).</summary>
        public static long L3 { get { Load(); return _l3 > 0 ? _l3 : 8L * 1024 * 1024; } }
        public static bool HasL3 { get { Load(); return _l3 > 0; } }

        public static int PCoreCount { get { return Cores.Count(c => c.IsPCore); } }
        public static int ECoreCount { get { return Hybrid ? Cores.Count(c => !c.IsPCore) : 0; } }

        /// <summary>Cores of a set (falls back to all cores when the set is empty, e.g. E-cores on a non-hybrid CPU).</summary>
        public static List<CoreInfo> Select(CoreSet set)
        {
            List<CoreInfo> all = Cores;
            List<CoreInfo> pick;
            if (set == CoreSet.PCores) pick = all.Where(c => c.IsPCore).ToList();
            else if (set == CoreSet.ECores) pick = Hybrid ? all.Where(c => !c.IsPCore).ToList() : new List<CoreInfo>();
            else pick = all;
            return pick.Count > 0 ? pick : all;
        }

        /// <summary>Physical core number of a logical processor (-1 when unknown).</summary>
        public static int CoreOf(int logical)
        {
            foreach (CoreInfo c in Cores) if (c.Logicals.Contains(logical)) return c.Index;
            return -1;
        }

        private static void Load()
        {
            if (_cores != null) return;
            lock (Lock)
            {
                if (_cores != null) return;
                var cores = new List<CoreInfo>();
                IntPtr buf = IntPtr.Zero;
                try
                {
                    uint len = 0;
                    GetLogicalProcessorInformationEx(RelationAll, IntPtr.Zero, ref len);
                    if (len > 0)
                    {
                        buf = Marshal.AllocHGlobal((int)len);
                        if (GetLogicalProcessorInformationEx(RelationAll, buf, ref len))
                        {
                            int off = 0;
                            while (off + 8 <= len)
                            {
                                int rel = Marshal.ReadInt32(buf, off);
                                int size = Marshal.ReadInt32(buf, off + 4);
                                if (size <= 0) break;
                                if (rel == RelationProcessorCore)
                                {
                                    byte eff = Marshal.ReadByte(buf, off + 9);
                                    int groups = Marshal.ReadInt16(buf, off + 30);
                                    ulong mask = 0;
                                    int group = -1;
                                    if (groups > 0)
                                    {
                                        mask = (ulong)Marshal.ReadInt64(buf, off + 32);
                                        group = Marshal.ReadInt16(buf, off + 40);
                                    }
                                    if (group == 0 && mask != 0)
                                    {
                                        var c = new CoreInfo { EfficiencyClass = eff };
                                        for (int b = 0; b < 64; b++) if ((mask & (1UL << b)) != 0) c.Logicals.Add(b);
                                        cores.Add(c);
                                    }
                                }
                                else if (rel == RelationCache)
                                {
                                    byte level = Marshal.ReadByte(buf, off + 8);
                                    long cacheSize = (uint)Marshal.ReadInt32(buf, off + 12);
                                    int type = Marshal.ReadInt32(buf, off + 16); // 0 unified, 1 instruction, 2 data
                                    if (level == 1 && type == 2) _l1 = Math.Max(_l1, cacheSize);
                                    else if (level == 2 && type != 1) _l2 = Math.Max(_l2, cacheSize);
                                    else if (level == 3) _l3 = Math.Max(_l3, cacheSize);
                                }
                                off += size;
                            }
                        }
                    }
                }
                catch (Exception ex) { Log.Warn(ex); }
                finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }

                if (cores.Count == 0)
                    foreach (int l in Native.FirstLogicalOfEachCore()) cores.Add(new CoreInfo { Logicals = new List<int> { l } });
                cores = cores.OrderBy(c => c.FirstLogical).ToList();
                for (int i = 0; i < cores.Count; i++) cores[i].Index = i;
                int maxEff = cores.Max(c => c.EfficiencyClass);
                int minEff = cores.Min(c => c.EfficiencyClass);
                _hybrid = maxEff != minEff;
                foreach (CoreInfo c in cores) c.IsPCore = !_hybrid || c.EfficiencyClass == maxEff;
                _cores = cores;
            }
        }

        /// <summary>"8 P + 16 E" on hybrid CPUs, empty otherwise.</summary>
        public static string HybridLabel
        {
            get { return Hybrid ? PCoreCount + " P + " + ECoreCount + " E" : ""; }
        }

        /// <summary>Pins the calling thread to a set of logical processors.</summary>
        public static void PinCurrentThread(IEnumerable<int> logicals)
        {
            ulong mask = 0;
            foreach (int l in logicals) if (l >= 0 && l < 64) mask |= 1UL << l;
            if (mask == 0) { Native.PinCurrentThread(-1); return; }
            Native.SetThreadAffinityMask(Native.GetCurrentThread(), new UIntPtr(mask));
        }
    }
}
