using System;
using System.Collections.Generic;

namespace WinCrashDoctor.Stress
{
    /// <summary>CPU all-core working set: Small stays in L1/L2 (highest clocks), Medium fills L2/L3, Large streams through RAM.</summary>
    public enum CpuDataSet { Small = 0, Medium = 1, Large = 2 }

    /// <summary>Normal alternates integer and SIMD work; Extreme runs SIMD only, unthrottled (more power and heat).</summary>
    public enum CpuMode { Normal = 0, Extreme = 1 }

    /// <summary>Steady keeps the same operands; Variable changes operands and workload every few minutes.</summary>
    public enum CpuLoadType { Steady = 0, Variable = 1 }

    /// <summary>Which instructions the verified CPU work uses.</summary>
    public enum CpuInstr { Mixed = 0, Simd = 1, Integer = 2 }

    /// <summary>Auto: one thread per logical processor, pinned. Fixed: a given number of threads, scheduled by Windows.</summary>
    public enum CpuThreadMode { Auto = 0, Fixed = 1 }

    /// <summary>Cores visited by the core-by-core test (P-cores / E-cores on hybrid Intel CPUs).</summary>
    public enum CoreSet { All = 0, PCores = 1, ECores = 2 }

    /// <summary>System memory test presets (patterns in <see cref="RamPatterns"/>).</summary>
    public enum RamPreset
    {
        /// <summary>Address values, moving inversions, random stream, walking bits, checkerboard.</summary>
        Standard = 0,
        /// <summary>Inversion- and random-heavy mix with mirror moves (TestMem5 "extreme"-style).</summary>
        Extreme = 1,
        /// <summary>Walking ones / zeros and checkerboard only: data-line and coupling faults.</summary>
        Walking = 2,
        /// <summary>Write, wait without touching the memory, verify: weak cells that lose their charge.</summary>
        BitFade = 3,
        /// <summary>Bursts of full load and idle: the memory controller and its voltage on violent swings.</summary>
        Spike = 4,
        /// <summary>Write-heavy sustained load: heats the modules (DDR5 PMIC) while still verifying.</summary>
        Heat = 5
    }

    /// <summary>GPU load shape (like a 3D "adaptive" test, on verified OpenCL compute).</summary>
    public enum GpuLoadMode
    {
        /// <summary>Constant intensity.</summary>
        Steady = 0,
        /// <summary>Intensity rises from the first value to the second, step by step, then starts over.</summary>
        Variable = 1,
        /// <summary>Alternates between two intensities at a fixed interval (down to 200 ms).</summary>
        Switch = 2
    }

    /// <summary>Stability certificate level: 1 h, 3 h, 6 h, 12 h (system: 1 h 30, 3 h, 8 h, 12 h).</summary>
    public enum CertLevel { Bronze = 0, Silver = 1, Gold = 2, Platinum = 3 }

    /// <summary>
    /// Options of one stage. Every field has a safe default, so a stage built without options (history written by
    /// older versions, suites) runs exactly as before.
    /// </summary>
    public sealed class StressOptions
    {
        // ---- CPU all-core
        public CpuDataSet CpuDataSet { get; set; }
        public CpuMode CpuMode { get; set; }
        public CpuLoadType CpuLoad { get; set; }
        public CpuInstr CpuInstr { get; set; }
        public CpuThreadMode CpuThreadMode { get; set; }
        /// <summary>Fixed thread count (0 = number of physical cores).</summary>
        public int CpuThreads { get; set; }

        // ---- CPU core by core
        public CoreSet CoreSet { get; set; }
        /// <summary>1 = one thread per core; 2 = both SMT siblings loaded.</summary>
        public int ThreadsPerCore { get; set; }
        public CpuInstr CoreInstr { get; set; }

        // ---- System memory
        public RamPreset RamPreset { get; set; }
        /// <summary>Share of the free memory tested (50-95 %).</summary>
        public int RamPercent { get; set; }
        /// <summary>Worker threads (0 = automatic).</summary>
        public int RamThreads { get; set; }
        /// <summary>Bit fade: minutes the memory is left untouched before it is read back.</summary>
        public int BitFadeMinutes { get; set; }

        // ---- Linpack-like
        /// <summary>Share of the free memory used by the matrices (5-60 %).</summary>
        public int LinpackPercent { get; set; }
        /// <summary>One thread per logical processor (true) or per physical core (false, the default).</summary>
        public bool LinpackAllThreads { get; set; }

        // ---- GPU compute
        public GpuLoadMode GpuMode { get; set; }
        /// <summary>Steady intensity, or first intensity / range start (10-100 %).</summary>
        public int GpuIntensity1 { get; set; }
        /// <summary>Second intensity / range end (0-100 %).</summary>
        public int GpuIntensity2 { get; set; }
        /// <summary>Switch interval (200-10000 ms).</summary>
        public int GpuSwitchMs { get; set; }
        /// <summary>Variable: increase per step (%), and seconds per step.</summary>
        public int GpuStep { get; set; }
        public int GpuStepSec { get; set; }

        // ---- Video memory
        public int VramPercent { get; set; }

        // ---- Storage
        /// <summary>"D:" etc.; null or empty = the drive holding %TEMP%.</summary>
        public string DiskDrive { get; set; }
        /// <summary>Test file size in GB (single tests; suites size it themselves).</summary>
        public int DiskGb { get; set; }

        public StressOptions()
        {
            ThreadsPerCore = 1;
            RamPercent = 90;
            BitFadeMinutes = 5;
            LinpackPercent = 25;
            GpuIntensity1 = 100;
            GpuIntensity2 = 30;
            GpuSwitchMs = 500;
            GpuStep = 10;
            GpuStepSec = 20;
            VramPercent = 80;
            DiskGb = 16;
        }

        public StressOptions Clone() { return (StressOptions)MemberwiseClone(); }

        /// <summary>Brings values read from settings (possibly hand-edited) back into their ranges.</summary>
        public StressOptions Sanitized()
        {
            var o = Clone();
            if (!Enum.IsDefined(typeof(CpuDataSet), o.CpuDataSet)) o.CpuDataSet = CpuDataSet.Small;
            if (!Enum.IsDefined(typeof(CpuMode), o.CpuMode)) o.CpuMode = CpuMode.Normal;
            if (!Enum.IsDefined(typeof(CpuLoadType), o.CpuLoad)) o.CpuLoad = CpuLoadType.Steady;
            if (!Enum.IsDefined(typeof(CpuInstr), o.CpuInstr)) o.CpuInstr = CpuInstr.Mixed;
            if (!Enum.IsDefined(typeof(CpuInstr), o.CoreInstr)) o.CoreInstr = CpuInstr.Mixed;
            if (!Enum.IsDefined(typeof(CpuThreadMode), o.CpuThreadMode)) o.CpuThreadMode = CpuThreadMode.Auto;
            if (!Enum.IsDefined(typeof(CoreSet), o.CoreSet)) o.CoreSet = CoreSet.All;
            if (!Enum.IsDefined(typeof(RamPreset), o.RamPreset)) o.RamPreset = RamPreset.Standard;
            if (!Enum.IsDefined(typeof(GpuLoadMode), o.GpuMode)) o.GpuMode = GpuLoadMode.Steady;
            o.CpuThreads = Clamp(o.CpuThreads, 0, 1024);
            o.ThreadsPerCore = Clamp(o.ThreadsPerCore, 1, 2);
            o.RamPercent = Clamp(o.RamPercent == 0 ? 90 : o.RamPercent, 50, 95);
            o.RamThreads = Clamp(o.RamThreads, 0, 256);
            o.BitFadeMinutes = Clamp(o.BitFadeMinutes == 0 ? 5 : o.BitFadeMinutes, 1, 60);
            o.LinpackPercent = Clamp(o.LinpackPercent == 0 ? 25 : o.LinpackPercent, 5, 60);
            o.GpuIntensity1 = Clamp(o.GpuIntensity1 == 0 ? 100 : o.GpuIntensity1, 10, 100);
            o.GpuIntensity2 = Clamp(o.GpuIntensity2, 0, 100);
            o.GpuSwitchMs = Clamp(o.GpuSwitchMs == 0 ? 500 : o.GpuSwitchMs, 200, 10000);
            o.GpuStep = Clamp(o.GpuStep == 0 ? 10 : o.GpuStep, 1, 50);
            o.GpuStepSec = Clamp(o.GpuStepSec == 0 ? 20 : o.GpuStepSec, 2, 600);
            o.VramPercent = Clamp(o.VramPercent == 0 ? 80 : o.VramPercent, 20, 90);
            o.DiskGb = Clamp(o.DiskGb == 0 ? 16 : o.DiskGb, 1, 256);
            if (o.DiskDrive != null && !System.Text.RegularExpressions.Regex.IsMatch(o.DiskDrive, "^[A-Za-z]:$")) o.DiskDrive = null;
            return o;
        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }

    /// <summary>One row of a custom schedule.</summary>
    public sealed class CustomStep
    {
        public StressStageKind Kind { get; set; }
        public int Minutes { get; set; }
    }

    /// <summary>Stress settings kept in the app settings (options of each test, custom schedule, safety).</summary>
    public sealed class StressSettings
    {
        public StressOptions Options { get; set; }
        public List<CustomStep> Custom { get; set; }
        /// <summary>Stop the whole schedule at the first failed stage (otherwise the next stages still run).</summary>
        public bool StopOnError { get; set; }
        /// <summary>An uncorrected WHEA hardware error ends the running stage at once.</summary>
        public bool StopOnWhea { get; set; }
        /// <summary>Thermal cutoffs (°C), held for <see cref="StressRunner.OverheatSustainSec"/> seconds.</summary>
        public int CpuCritC { get; set; }
        public int GpuCritC { get; set; }
        /// <summary>Play a sound on error and at the end of the schedule.</summary>
        public bool Sound { get; set; }
        /// <summary>Show the Monitoring tab when a test starts.</summary>
        public bool AutoMonitor { get; set; }
        /// <summary>Record every sensor once per second to a CSV file during a run.</summary>
        public bool RecordCsv { get; set; }
        public CertLevel CertLevel { get; set; }
        /// <summary>Last plan picked in the page.</summary>
        public StressPlanKind LastPlan { get; set; }

        public StressSettings()
        {
            Options = new StressOptions();
            Custom = new List<CustomStep>();
            StopOnWhea = true;
            CpuCritC = 100;
            GpuCritC = 95;
            Sound = true;
            RecordCsv = true;
        }

        public StressSettings Sanitized()
        {
            var s = (StressSettings)MemberwiseClone();
            s.Options = (Options ?? new StressOptions()).Sanitized();
            s.Custom = new List<CustomStep>();
            if (Custom != null)
                foreach (CustomStep c in Custom)
                    if (c != null && Enum.IsDefined(typeof(StressStageKind), c.Kind) && s.Custom.Count < 40)
                        s.Custom.Add(new CustomStep { Kind = c.Kind, Minutes = Math.Max(1, Math.Min(720, c.Minutes)) });
            s.CpuCritC = CpuCritC < 70 || CpuCritC > 110 ? 100 : CpuCritC;
            s.GpuCritC = GpuCritC < 60 || GpuCritC > 105 ? 95 : GpuCritC;
            if (!Enum.IsDefined(typeof(CertLevel), s.CertLevel)) s.CertLevel = CertLevel.Bronze;
            if (!Enum.IsDefined(typeof(StressPlanKind), s.LastPlan)) s.LastPlan = StressPlanKind.Quick;
            return s;
        }

        /// <summary>The settings saved with the app settings (sanitized), or defaults.</summary>
        public static StressSettings Current
        {
            get
            {
                AppSettings a = Localizer.CachedSettings;
                return (a != null && a.Stress != null ? a.Stress : new StressSettings()).Sanitized();
            }
        }

        public static void Save(StressSettings s)
        {
            AppSettings a = Localizer.CachedSettings ?? new AppSettings();
            a.Stress = s.Sanitized();
            Localizer.SaveFullSettings(a);
        }
    }
}
