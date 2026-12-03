using System;
using System.Collections.Generic;
using System.Linq;

namespace WinCrashDoctor.Stress
{
    /// <summary>What the user picks in the stress page. Values are stored in the history: append only.</summary>
    public enum StressPlanKind
    {
        Quick = 0,
        Thorough = 1,
        CpuAllCore = 2,
        CpuPerCore = 3,
        GpuCompute = 4,
        Vram = 5,
        Transient = 6,
        Ram = 7,
        Disk = 8,
        Linpack = 9,
        CpuRam = 10,
        Power = 11,
        Monitor = 12,
        Custom = 13,
        CertCpu = 14,
        CertMemory = 15,
        CertGpu = 16,
        CertSystem = 17,
        CertSystemNoGpu = 18
    }

    /// <summary>One building block of a plan. Every stage verifies its own results. Append only (history).</summary>
    public enum StressStageKind
    {
        CpuAllCore = 0,
        CpuPerCore = 1,
        GpuCompute = 2,
        Vram = 3,
        Transient = 4,
        Ram = 5,
        Disk = 6,
        /// <summary>Dense matrix multiplication (Linpack-like), verified by a Freivalds check and run-to-run checksums.</summary>
        Linpack = 7,
        /// <summary>CPU all-core load and the memory test at the same time.</summary>
        CpuRam = 8,
        /// <summary>Maximum steady CPU + GPU load together: power supply, VRM and case cooling.</summary>
        Power = 9,
        /// <summary>No load: records the sensors and Windows hardware errors (run a game or your own workload).</summary>
        Monitor = 10
    }

    /// <summary>Which part the thermal watchdog stopped a stage for.</summary>
    public enum OverheatPart
    {
        None = 0,
        Cpu = 1,
        Gpu = 2
    }

    public enum StressOutcome
    {
        Passed = 0,
        Warning = 1,
        Failed = 2,
        Skipped = 3,
        Stopped = 4,
        /// <summary>The PC crashed or rebooted while this stage was running (found at next launch).</summary>
        Interrupted = 5
    }

    public sealed class StressStage
    {
        public StressStageKind Kind { get; set; }
        public int DurationSec { get; set; }
        /// <summary>Per-core stage: seconds spent on each physical core.</summary>
        public int PerCoreSec { get; set; }
        /// <summary>Disk stage: bytes written then read back per cycle.</summary>
        public long DiskSpanBytes { get; set; }
        /// <summary>Options of this stage (null = defaults).</summary>
        public StressOptions Opt { get; set; }
        /// <summary>Short description of the options, shown next to the stage name ("Large · Extreme").</summary>
        public string Variant { get; set; }

        public StressOptions Options { get { return (Opt ?? new StressOptions()).Sanitized(); } }

        public static bool IsGpu(StressStageKind k)
        {
            return k == StressStageKind.GpuCompute || k == StressStageKind.Vram || k == StressStageKind.Transient || k == StressStageKind.Power;
        }

        public static bool LoadsCpu(StressStageKind k)
        {
            return k == StressStageKind.CpuAllCore || k == StressStageKind.CpuPerCore || k == StressStageKind.Transient
                || k == StressStageKind.Linpack || k == StressStageKind.CpuRam || k == StressStageKind.Power;
        }
    }

    public sealed class StressPlan
    {
        public StressPlanKind Kind { get; set; }
        public List<StressStage> Stages { get; set; }
        /// <summary>Certificate plans only.</summary>
        public CertLevel? Level { get; set; }
        public int TotalSec { get { return Stages.Sum(s => s.DurationSec); } }
        public long DiskBytes { get { return Stages.Where(s => s.Kind == StressStageKind.Disk).Sum(s => s.DiskSpanBytes); } }
        public bool Uses(StressStageKind k) { return Stages.Any(s => s.Kind == k); }
        public bool UsesGpu { get { return Stages.Any(s => StressStage.IsGpu(s.Kind)); } }
        public bool IsCertificate { get { return Level.HasValue; } }
    }

    /// <summary>One live tile of the page (already localized by the engine).</summary>
    public sealed class StressTile
    {
        public string Title { get; set; }
        public string Value { get; set; }
        public string Sub { get; set; }
        /// <summary>0 neutral, 1 good, 2 bad.</summary>
        public int Tone { get; set; }

        public static StressTile Make(string title, string value, string sub, int tone = 0)
        {
            return new StressTile { Title = title, Value = value, Sub = sub, Tone = tone };
        }
    }

    /// <summary>Snapshot sent to the UI about once per second.</summary>
    public sealed class StressSample
    {
        public int StageIndex { get; set; }
        public int StageCount { get; set; }
        public StressStageKind Kind { get; set; }
        public string StageName { get; set; }
        public string Status { get; set; }
        public double StageElapsedSec { get; set; }
        public double StageTotalSec { get; set; }
        public double RunElapsedSec { get; set; }
        public double RunTotalSec { get; set; }
        public StressTile[] Tiles { get; set; }
        /// <summary>Chart series; NaN = no value.</summary>
        public double Series1 { get; set; }
        public double Series2 { get; set; }
        public string Legend { get; set; }
        public int Errors { get; set; }
        public string LogLine { get; set; }
        /// <summary>Log line that reports an error (optional sound).</summary>
        public bool LogIsError { get; set; }
    }

    public sealed class StressStageResult
    {
        public StressStageKind Kind { get; set; }
        public string Name { get; set; }
        public string Variant { get; set; }
        public StressOutcome Outcome { get; set; }
        public string Summary { get; set; }
        public string Advice { get; set; }
        public List<string> FixIds { get; set; }
        public double DurationSec { get; set; }
        /// <summary>Peak / lowest sensor values during the stage ("CPU 87 °C", "12 V min 11.86 V"…), already formatted.</summary>
        public List<string> Peaks { get; set; }
        /// <summary>Interrupted stages: the last sensor readings saved before the PC went down.</summary>
        public List<string> LastSensors { get; set; }
        /// <summary>Errors counted by the engine (0 when it stopped at the first one).</summary>
        public long ErrorCount { get; set; }
    }

    public sealed class StressRunRecord
    {
        public DateTime Time { get; set; }
        public StressPlanKind Plan { get; set; }
        public string PlanName { get; set; }
        public bool Completed { get; set; }
        public List<StressStageResult> Stages { get; set; }
        /// <summary>Certificate level (-1 = not a certificate).</summary>
        public int Level { get; set; }
        /// <summary>CSV sensor log of the run, when recorded.</summary>
        public string SensorLog { get; set; }

        public StressRunRecord() { Level = -1; }

        public bool AnyFailure
        {
            get { return Stages != null && Stages.Any(s => s.Outcome == StressOutcome.Failed || s.Outcome == StressOutcome.Interrupted); }
        }

        /// <summary>A certificate is granted for a complete run where every stage passed.</summary>
        public bool Certified
        {
            get
            {
                return Level >= 0 && Completed && Stages != null && Stages.Count > 0
                    && Stages.All(s => s.Outcome == StressOutcome.Passed);
            }
        }
    }

    /// <summary>Written at each stage start and removed at the end: if it survives, the PC went down mid-test.</summary>
    public sealed class StressRunningMarker
    {
        public DateTime Started { get; set; }
        public StressPlanKind Plan { get; set; }
        public int Level { get; set; }
        public int StageIndex { get; set; }
        public int StageCount { get; set; }
        public StressStageKind Stage { get; set; }
        public string Variant { get; set; }
        public DateTime StageStarted { get; set; }
        public List<StressStageResult> Done { get; set; }
        public string SensorLog { get; set; }
        /// <summary>Key sensor readings, refreshed every few seconds while the stage runs.</summary>
        public List<string> LastSensors { get; set; }
        public DateTime LastSensorsTime { get; set; }
    }
}
