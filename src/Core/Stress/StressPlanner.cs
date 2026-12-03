using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WinCrashDoctor.Stress
{
    /// <summary>
    /// Builds the test plans. "Quick" is a ~20 min screening, "Thorough" a ~3 h run to leave overnight, the
    /// certificates are fixed recipes of 1 h to 12 h, single tests and custom schedules follow the user's options.
    /// Durations follow common practice (CoreCycler per-core cycling, memtest_vulkan warm-up, RAM coverage).
    /// </summary>
    public static class StressPlanner
    {
        private const long GB = 1024L * 1024L * 1024L;

        public static int PhysicalCores { get { return Math.Max(1, Native.FirstLogicalOfEachCore().Count); } }

        public static StressPlan Build(StressPlanKind kind, int minutes) { return Build(kind, minutes, StressSettings.Current); }

        public static StressPlan Build(StressPlanKind kind, int minutes, StressSettings settings)
        {
            settings = (settings ?? new StressSettings()).Sanitized();
            StressOptions o = settings.Options;
            int cores = PhysicalCores;
            var stages = new List<StressStage>();
            CertLevel? level = null;
            switch (kind)
            {
                case StressPlanKind.Quick:
                    stages.Add(Stage(StressStageKind.CpuAllCore, 4 * 60));
                    stages.Add(PerCore(cores, Clamp(240 / cores, 20, 45)));
                    stages.Add(Stage(StressStageKind.Ram, 5 * 60));
                    stages.Add(Stage(StressStageKind.GpuCompute, 3 * 60));
                    stages.Add(Stage(StressStageKind.Vram, 3 * 60));
                    stages.Add(Stage(StressStageKind.Transient, 2 * 60));
                    stages.Add(Disk(150, 8 * GB, null));
                    break;
                case StressPlanKind.Thorough:
                    stages.Add(Stage(StressStageKind.CpuAllCore, 20 * 60));
                    stages.Add(PerCore(cores, Clamp(90 * 60 / cores, 120, 360)));
                    stages.Add(Stage(StressStageKind.Ram, 60 * 60));
                    stages.Add(Stage(StressStageKind.GpuCompute, 20 * 60));
                    stages.Add(Stage(StressStageKind.Vram, 20 * 60));
                    stages.Add(Stage(StressStageKind.Transient, 10 * 60));
                    stages.Add(Disk(30 * 60, 64 * GB, null)); // total writes capped by DiskWriteCap (192 GB), not by the 30 min
                    break;
                case StressPlanKind.CpuPerCore:
                {
                    int n = Topology.Select(o.CoreSet).Count;
                    stages.Add(WithOpt(PerCore(n, Clamp(minutes, 1, 30) * 60), o));
                    break;
                }
                case StressPlanKind.Disk:
                    stages.Add(WithOpt(Disk(Clamp(minutes, 1, 120) * 60, o.DiskGb * GB, o.DiskDrive), o)); // total writes capped by DiskWriteCap
                    break;
                case StressPlanKind.Monitor:
                    stages.Add(WithOpt(Stage(StressStageKind.Monitor, Clamp(minutes, 1, 720) * 60), o));
                    break;
                case StressPlanKind.Custom:
                    foreach (CustomStep c in settings.Custom)
                        stages.Add(StageFor(c.Kind, c.Minutes * 60, o));
                    break;
                case StressPlanKind.CertCpu:
                case StressPlanKind.CertMemory:
                case StressPlanKind.CertGpu:
                case StressPlanKind.CertSystem:
                case StressPlanKind.CertSystemNoGpu:
                    level = settings.CertLevel;
                    stages.AddRange(Certificate(kind, settings.CertLevel, o));
                    break;
                default:
                    stages.Add(WithOpt(Stage(StageOf(kind), Clamp(minutes, 1, 120) * 60), o));
                    break;
            }
            return new StressPlan { Kind = kind, Stages = stages, Level = level };
        }

        public static bool IsSuite(StressPlanKind k) { return k == StressPlanKind.Quick || k == StressPlanKind.Thorough; }

        public static bool IsCertificate(StressPlanKind k) { return k >= StressPlanKind.CertCpu && k <= StressPlanKind.CertSystemNoGpu; }

        /// <summary>Plans with their own fixed duration (no duration slider).</summary>
        public static bool HasFixedDuration(StressPlanKind k) { return IsSuite(k) || IsCertificate(k) || k == StressPlanKind.Custom; }

        public static StressStageKind StageOf(StressPlanKind k)
        {
            switch (k)
            {
                case StressPlanKind.CpuAllCore: return StressStageKind.CpuAllCore;
                case StressPlanKind.CpuPerCore: return StressStageKind.CpuPerCore;
                case StressPlanKind.GpuCompute: return StressStageKind.GpuCompute;
                case StressPlanKind.Vram: return StressStageKind.Vram;
                case StressPlanKind.Transient: return StressStageKind.Transient;
                case StressPlanKind.Ram: return StressStageKind.Ram;
                case StressPlanKind.Disk: return StressStageKind.Disk;
                case StressPlanKind.Linpack: return StressStageKind.Linpack;
                case StressPlanKind.CpuRam: return StressStageKind.CpuRam;
                case StressPlanKind.Power: return StressStageKind.Power;
                case StressPlanKind.Monitor: return StressStageKind.Monitor;
                default: return StressStageKind.CpuAllCore;
            }
        }

        /// <summary>A stage of any kind lasting about <paramref name="sec"/>, with the given options.</summary>
        public static StressStage StageFor(StressStageKind k, int sec, StressOptions o)
        {
            sec = Math.Max(30, sec);
            switch (k)
            {
                case StressStageKind.CpuPerCore:
                {
                    int n = Topology.Select(o.CoreSet).Count;
                    return WithOpt(PerCore(n, Math.Max(10, sec / Math.Max(1, n))), o);
                }
                case StressStageKind.Disk:
                    return WithOpt(Disk(sec, o.DiskGb * GB, o.DiskDrive), o);
                default:
                    return WithOpt(Stage(k, sec), o);
            }
        }

        // ==================== Certificates ====================
        /// <summary>Total duration of a certificate in minutes.</summary>
        public static int CertMinutes(StressPlanKind k, CertLevel l)
        {
            int[] d;
            if (k == StressPlanKind.CertSystem) d = new[] { 90, 180, 480, 720 };
            else if (k == StressPlanKind.CertSystemNoGpu) d = new[] { 60, 120, 390, 600 };
            else d = new[] { 60, 180, 360, 720 };
            return d[(int)l];
        }

        private struct Part
        {
            public StressStageKind Kind;
            public int Percent;
            public Action<StressOptions> Tune;
            public Part(StressStageKind k, int pct, Action<StressOptions> tune = null) { Kind = k; Percent = pct; Tune = tune; }
        }

        private static IEnumerable<StressStage> Certificate(StressPlanKind kind, CertLevel level, StressOptions user)
        {
            var parts = new List<Part>();
            bool silver = level >= CertLevel.Silver, gold = level >= CertLevel.Gold, plat = level == CertLevel.Platinum;
            Action<StressOptions> large = x => { x.CpuDataSet = CpuDataSet.Large; x.CpuLoad = silver ? CpuLoadType.Variable : CpuLoadType.Steady; };
            Action<StressOptions> small = x => { x.CpuDataSet = CpuDataSet.Small; };
            Action<StressOptions> extreme = x => { x.CpuDataSet = CpuDataSet.Medium; x.CpuMode = CpuMode.Extreme; };
            Action<StressOptions> smt = x => { x.ThreadsPerCore = gold ? 2 : 1; };
            Action<StressOptions> gpuSteady = x => { x.GpuMode = GpuLoadMode.Steady; x.GpuIntensity1 = 100; };
            Action<StressOptions> gpuSwitch = x => { x.GpuMode = GpuLoadMode.Switch; x.GpuIntensity1 = 100; x.GpuIntensity2 = 20; x.GpuSwitchMs = 300; };
            Action<StressOptions> gpuVar = x => { x.GpuMode = GpuLoadMode.Variable; x.GpuIntensity1 = 20; x.GpuIntensity2 = 100; x.GpuStep = 10; x.GpuStepSec = 15; };
            Action<StressOptions> ramStd = x => x.RamPreset = RamPreset.Standard;
            Action<StressOptions> ramExt = x => x.RamPreset = RamPreset.Extreme;

            switch (kind)
            {
                case StressPlanKind.CertCpu:
                    if (!silver)
                    {
                        parts.Add(new Part(StressStageKind.CpuAllCore, 30, large));
                        parts.Add(new Part(StressStageKind.CpuAllCore, 30, small));
                        parts.Add(new Part(StressStageKind.CpuAllCore, 20, extreme));
                        parts.Add(new Part(StressStageKind.CpuPerCore, 20, smt));
                    }
                    else
                    {
                        parts.Add(new Part(StressStageKind.CpuAllCore, plat ? 20 : 25, large));
                        parts.Add(new Part(StressStageKind.CpuAllCore, 20, small));
                        parts.Add(new Part(StressStageKind.CpuAllCore, 15, extreme));
                        if (plat) parts.Add(new Part(StressStageKind.CpuAllCore, 5, x => { x.CpuDataSet = CpuDataSet.Small; x.CpuMode = CpuMode.Extreme; x.CpuInstr = CpuInstr.Simd; }));
                        parts.Add(new Part(StressStageKind.CpuPerCore, 25, smt));
                        parts.Add(new Part(StressStageKind.Linpack, 15));
                    }
                    break;
                case StressPlanKind.CertMemory:
                    if (!silver)
                    {
                        parts.Add(new Part(StressStageKind.Ram, 60, ramStd));
                        parts.Add(new Part(StressStageKind.Ram, 40, ramExt));
                    }
                    else if (!gold)
                    {
                        parts.Add(new Part(StressStageKind.Ram, 40, ramStd));
                        parts.Add(new Part(StressStageKind.Ram, 30, ramExt));
                        parts.Add(new Part(StressStageKind.CpuRam, 30, ramStd));
                    }
                    else
                    {
                        parts.Add(new Part(StressStageKind.Ram, plat ? 25 : 30, ramStd));
                        parts.Add(new Part(StressStageKind.Ram, 25, ramExt));
                        parts.Add(new Part(StressStageKind.Ram, 10, x => x.RamPreset = RamPreset.Walking));
                        if (plat) parts.Add(new Part(StressStageKind.Ram, 10, x => x.RamPreset = RamPreset.Heat));
                        parts.Add(new Part(StressStageKind.CpuRam, plat ? 20 : 25, ramExt));
                        parts.Add(new Part(StressStageKind.Ram, 10, x => { x.RamPreset = RamPreset.BitFade; x.BitFadeMinutes = plat ? 20 : 10; }));
                    }
                    break;
                case StressPlanKind.CertGpu:
                    if (!silver)
                    {
                        parts.Add(new Part(StressStageKind.GpuCompute, 40, gpuSteady));
                        parts.Add(new Part(StressStageKind.Vram, 40));
                        parts.Add(new Part(StressStageKind.GpuCompute, 20, gpuSwitch));
                    }
                    else
                    {
                        parts.Add(new Part(StressStageKind.GpuCompute, gold ? 30 : 35, gpuSteady));
                        parts.Add(new Part(StressStageKind.Vram, 30));
                        parts.Add(new Part(StressStageKind.GpuCompute, gold ? 15 : 20, gpuSwitch));
                        parts.Add(new Part(StressStageKind.GpuCompute, 15, gpuVar));
                        if (gold) parts.Add(new Part(StressStageKind.Transient, 10));
                    }
                    break;
                case StressPlanKind.CertSystem:
                    if (!silver)
                    {
                        parts.Add(new Part(StressStageKind.CpuAllCore, 15, large));
                        parts.Add(new Part(StressStageKind.CpuAllCore, 10, small));
                        parts.Add(new Part(StressStageKind.CpuPerCore, 10));
                        parts.Add(new Part(StressStageKind.Ram, 20, ramStd));
                        parts.Add(new Part(StressStageKind.GpuCompute, 15, gpuSteady));
                        parts.Add(new Part(StressStageKind.Vram, 10));
                        parts.Add(new Part(StressStageKind.Power, 15));
                        parts.Add(new Part(StressStageKind.Transient, 5));
                    }
                    else
                    {
                        parts.Add(new Part(StressStageKind.CpuAllCore, 12, large));
                        parts.Add(new Part(StressStageKind.CpuAllCore, 8, small));
                        parts.Add(new Part(StressStageKind.CpuPerCore, 10, smt));
                        parts.Add(new Part(StressStageKind.Linpack, 5));
                        parts.Add(new Part(StressStageKind.Ram, 15, ramStd));
                        parts.Add(new Part(StressStageKind.CpuRam, 10, ramExt));
                        parts.Add(new Part(StressStageKind.GpuCompute, gold ? 7 : 12, gpuSteady));
                        if (gold) parts.Add(new Part(StressStageKind.GpuCompute, 5, gpuSwitch));
                        parts.Add(new Part(StressStageKind.Vram, 8));
                        parts.Add(new Part(StressStageKind.Power, 15));
                        parts.Add(new Part(StressStageKind.Transient, 5));
                    }
                    break;
                default: // system without GPU
                    if (!silver)
                    {
                        parts.Add(new Part(StressStageKind.CpuAllCore, 25, large));
                        parts.Add(new Part(StressStageKind.CpuAllCore, 20, small));
                        parts.Add(new Part(StressStageKind.Ram, 35, ramStd));
                        parts.Add(new Part(StressStageKind.CpuRam, 20, ramStd));
                    }
                    else
                    {
                        parts.Add(new Part(StressStageKind.CpuAllCore, 20, large));
                        parts.Add(new Part(StressStageKind.CpuAllCore, 15, small));
                        parts.Add(new Part(StressStageKind.CpuPerCore, 15, smt));
                        parts.Add(new Part(StressStageKind.Linpack, 10));
                        parts.Add(new Part(StressStageKind.Ram, 25, ramStd));
                        parts.Add(new Part(StressStageKind.CpuRam, 15, ramExt));
                    }
                    break;
            }

            int total = CertMinutes(kind, level) * 60;
            foreach (Part p in parts)
            {
                // Certificates use fixed recipes; only machine-specific choices (drive, RAM share) come from the user's options.
                var o = new StressOptions { RamPercent = user.RamPercent, VramPercent = user.VramPercent, LinpackPercent = user.LinpackPercent };
                if (p.Tune != null) p.Tune(o);
                yield return StageFor(p.Kind, total * p.Percent / 100, o);
            }
        }

        // ==================== Building blocks ====================
        private static StressStage Stage(StressStageKind k, int sec) { return new StressStage { Kind = k, DurationSec = sec }; }

        private static StressStage WithOpt(StressStage s, StressOptions o)
        {
            s.Opt = o != null ? o.Sanitized() : null;
            s.Variant = s.Opt != null ? StressText.VariantRef(s.Kind, s.Opt) : null;
            return s;
        }

        private static StressStage PerCore(int cores, int perCoreSec)
        {
            return new StressStage { Kind = StressStageKind.CpuPerCore, PerCoreSec = perCoreSec, DurationSec = perCoreSec * Math.Max(1, cores) };
        }

        private static StressStage Disk(int sec, long span, string drive)
        {
            return new StressStage { Kind = StressStageKind.Disk, DurationSec = sec, DiskSpanBytes = DiskSpanFor(span, drive) };
        }

        /// <summary>
        /// Never use more than 40 % of the free space, and always leave <see cref="DiskReserve"/> free.
        /// Reads the free space now: the disk stage calls it again when it starts (the plan may be hours old).
        /// </summary>
        public static long DiskSpanFor(long wanted, string drive = null)
        {
            try
            {
                var d = new DriveInfo(DriveRoot(drive));
                long free = d.AvailableFreeSpace;
                long span = Math.Min(wanted, Math.Min((long)(free * 0.4), free - DiskReserve(d.TotalSize)));
                span -= span % (4L * 1024 * 1024);
                return Math.Max(0, span);
            }
            catch (Exception ex) { Log.Warn(ex); return 0; }
        }

        /// <summary>Free space the disk test always leaves on the volume: 10 % of its size, at least 10 GB.</summary>
        public static long DiskReserve(long volumeBytes) { return Math.Max(volumeBytes / 10, 10 * GB); }

        /// <summary>
        /// Upper bound on what one disk stage writes in total (all write passes): 3 spans, at least 64 GB. Once it
        /// is reached the stage ends early as passed — looping full passes until the time runs out would write
        /// terabytes on a fast NVMe (wear for no extra coverage). Thorough (64 GB span) ≤ 192 GB, Quick / Disk ≤ 64 GB.
        /// </summary>
        public static long DiskWriteCap(long span) { return Math.Max(span * 3, 64 * GB); }

        /// <summary>The drive holding %TEMP% ("C:").</summary>
        public static string TestDrive
        {
            get { try { return Path.GetPathRoot(Path.GetTempPath()).TrimEnd('\\'); } catch { return "C:"; } }
        }

        /// <summary>"D:" when a valid drive is chosen, otherwise <see cref="TestDrive"/>.</summary>
        public static string DriveOf(string drive)
        {
            return string.IsNullOrEmpty(drive) ? TestDrive : drive.Substring(0, 2).ToUpperInvariant();
        }

        public static string DriveRoot(string drive) { return DriveOf(drive) + "\\"; }

        /// <summary>Fixed, ready drives a disk test can use ("C:", "D:"…).</summary>
        public static List<string> FixedDrives()
        {
            var list = new List<string>();
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    try { if (d.DriveType == DriveType.Fixed && d.IsReady) list.Add(d.Name.Substring(0, 2).ToUpperInvariant()); }
                    catch { }
                }
            }
            catch (Exception ex) { Log.Warn(ex); }
            if (!list.Contains(TestDrive)) list.Insert(0, TestDrive);
            return list;
        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }
}
