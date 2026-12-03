using System;
namespace WinCrashDoctor.Stress
{
    /// <summary>Short labels shared by the stress engines and the page (6 languages).</summary>
    internal static class StressText
    {

        public static string PlanName(StressPlanKind k)
        {
            switch (k)
            {
                case StressPlanKind.Quick: return Localizer.S("stress_text.quick_test");
                case StressPlanKind.Thorough: return Localizer.S("stress_text.thorough_test");
                case StressPlanKind.CpuAllCore: return StageName(StressStageKind.CpuAllCore);
                case StressPlanKind.CpuPerCore: return StageName(StressStageKind.CpuPerCore);
                case StressPlanKind.GpuCompute: return StageName(StressStageKind.GpuCompute);
                case StressPlanKind.Vram: return StageName(StressStageKind.Vram);
                case StressPlanKind.Transient: return StageName(StressStageKind.Transient);
                case StressPlanKind.Ram: return StageName(StressStageKind.Ram);
                case StressPlanKind.Linpack: return StageName(StressStageKind.Linpack);
                case StressPlanKind.CpuRam: return StageName(StressStageKind.CpuRam);
                case StressPlanKind.Power: return StageName(StressStageKind.Power);
                case StressPlanKind.Monitor: return StageName(StressStageKind.Monitor);
                case StressPlanKind.Custom: return Localizer.S("stress_text.custom_schedule");
                case StressPlanKind.CertCpu: return Localizer.S("stress_text.cert_cpu");
                case StressPlanKind.CertMemory: return Localizer.S("stress_text.cert_memory");
                case StressPlanKind.CertGpu: return Localizer.S("stress_text.cert_gpu");
                case StressPlanKind.CertSystem: return Localizer.S("stress_text.cert_system");
                case StressPlanKind.CertSystemNoGpu: return Localizer.S("stress_text.cert_system_no_gpu");
                default: return StageName(StressStageKind.Disk);
            }
        }

        public static string StageName(StressStageKind k)
        {
            switch (k)
            {
                case StressStageKind.CpuAllCore: return Localizer.S("stress_text.cpu_all_cores");
                case StressStageKind.CpuPerCore: return Localizer.S("stress_text.cpu_core_by_core");
                case StressStageKind.GpuCompute: return Localizer.S("stress_text.gpu_verified_compute");
                case StressStageKind.Vram: return Localizer.S("stress_text.video_memory_vram");
                case StressStageKind.Transient: return Localizer.S("stress_text.cpu_gpu_load_spikes");
                case StressStageKind.Ram: return Localizer.S("stress_text.system_memory_ram");
                case StressStageKind.Linpack: return Localizer.S("stress_text.linpack");
                case StressStageKind.CpuRam: return Localizer.S("stress_text.cpu_ram");
                case StressStageKind.Power: return Localizer.S("stress_text.power");
                case StressStageKind.Monitor: return Localizer.S("stress_text.monitor_only");
                default: return Localizer.S("stress_text.ssd_write_read_back");
            }
        }

        public static string CpuTemp { get { return Localizer.S("stress_text.cpu_temperature"); } }

        public static string CpuTempState(Stress.CpuTempState s)
        {
            switch (s)
            {
                case Stress.CpuTempState.Starting: return Localizer.S("stress_text.waiting_for_permission");
                case Stress.CpuTempState.NoPawnIo: return Localizer.S("stress_text.pawnio_driver_missing");
                case Stress.CpuTempState.Declined: return Localizer.S("stress_text.permission_declined");
                case Stress.CpuTempState.Unavailable: return Localizer.S("stress_text.sensor_unreadable");
                default: return Localizer.S("stress_text.turned_off");
            }
        }

        public static string Calibrating { get { return Localizer.S("stress_text.calibrating"); } }
        public static string NotAvailable { get { return Localizer.S("stress_text.n_a"); } }
        public static string Max { get { return Localizer.S("stress_text.max"); } }
        public static string Errors { get { return Localizer.S("stress_text.errors"); } }
        public static string Verified { get { return Localizer.S("stress_text.verified_computations"); } }
        public static string NoMismatch { get { return Localizer.S("stress_text.no_mismatch"); } }
        public static string EffectiveClock { get { return Localizer.S("stress_text.cpu_clock"); } }
        public static string CoreClock { get { return Localizer.S("stress_text.core_clock"); } }
        public static string Threads { get { return Localizer.S("stress_text.threads"); } }
        public static string Core { get { return Localizer.S("stress_text.core_under_test"); } }
        public static string GpuClock { get { return Localizer.S("stress_text.gpu_clock"); } }
        public static string GpuPower { get { return Localizer.S("stress_text.gpu_power"); } }
        public static string GpuTemp { get { return Localizer.S("stress_text.gpu_temperature"); } }
        public static string Throughput { get { return Localizer.S("stress_text.throughput"); } }
        public static string Latency { get { return Localizer.S("stress_text.peak_latency"); } }
        public static string Tested { get { return Localizer.S("stress_text.memory_tested"); } }
        public static string Coverage { get { return Localizer.S("stress_text.coverage"); } }
        public static string Ready { get { return Localizer.S("stress_text.ready_to_start"); } }
        public static string CpuInconsistent
        {
            get
            {
                return Localizer.S("stress_text.the_same_computation_gave_two_different");
            }
        }

        public static string LevelName(CertLevel l)
        {
            switch (l)
            {
                case CertLevel.Silver: return Localizer.S("stress_text.level_silver");
                case CertLevel.Gold: return Localizer.S("stress_text.level_gold");
                case CertLevel.Platinum: return Localizer.S("stress_text.level_platinum");
                default: return Localizer.S("stress_text.level_bronze");
            }
        }

        /// <summary>Plan name with the certificate level ("System certificate · Gold").</summary>
        public static string PlanTitle(StressPlanKind k, int level)
        {
            return PlanName(k) + (level >= 0 && level <= 3 ? " · " + LevelName((CertLevel)level) : "");
        }

        public static string RamPresetName(RamPreset p) { return Localizer.S(RamPresetKey(p)); }

        public static string RamPresetKey(RamPreset p)
        {
            switch (p)
            {
                case RamPreset.Extreme: return "stress_opt.ram_extreme";
                case RamPreset.Walking: return "stress_opt.ram_walking";
                case RamPreset.BitFade: return "stress_opt.ram_bitfade";
                case RamPreset.Spike: return "stress_opt.ram_spike";
                case RamPreset.Heat: return "stress_opt.ram_heat";
                default: return "stress_opt.ram_standard";
            }
        }

        public static string RamPresetDescKey(RamPreset p)
        {
            switch (p)
            {
                case RamPreset.Extreme: return "stress_opt.ram_extreme_desc";
                case RamPreset.Walking: return "stress_opt.ram_walking_desc";
                case RamPreset.BitFade: return "stress_opt.ram_bitfade_desc";
                case RamPreset.Spike: return "stress_opt.ram_spike_desc";
                case RamPreset.Heat: return "stress_opt.ram_heat_desc";
                default: return "stress_opt.ram_standard_desc";
            }
        }

        /// <summary>
        /// Deferred description of a stage's options ("Large data set · Extreme"), rendered in the display language
        /// (it is kept in the history). Empty when every option is at its default.
        /// </summary>
        public static string VariantRef(StressStageKind k, StressOptions o)
        {
            var parts = new System.Collections.Generic.List<string>();
            switch (k)
            {
                case StressStageKind.CpuAllCore:
                    parts.Add(Localizer.Ref(o.CpuDataSet == CpuDataSet.Large ? "stress_opt.dataset_large" : o.CpuDataSet == CpuDataSet.Medium ? "stress_opt.dataset_medium" : "stress_opt.dataset_small"));
                    if (o.CpuMode == CpuMode.Extreme) parts.Add(Localizer.Ref("stress_opt.mode_extreme"));
                    if (o.CpuLoad == CpuLoadType.Variable) parts.Add(Localizer.Ref("stress_opt.load_variable"));
                    if (o.CpuInstr != CpuInstr.Mixed) parts.Add(Localizer.Ref(o.CpuInstr == CpuInstr.Simd ? "stress_opt.instr_simd" : "stress_opt.instr_integer"));
                    if (o.CpuThreadMode == CpuThreadMode.Fixed) parts.Add(Localizer.Ref("stress_opt.n_threads", o.CpuThreads > 0 ? o.CpuThreads : StressPlanner.PhysicalCores));
                    break;
                case StressStageKind.CpuPerCore:
                    if (o.CoreSet != CoreSet.All) parts.Add(Localizer.Ref(o.CoreSet == CoreSet.PCores ? "stress_opt.cores_p" : "stress_opt.cores_e"));
                    if (o.ThreadsPerCore == 2) parts.Add(Localizer.Ref("stress_opt.smt2"));
                    if (o.CoreInstr != CpuInstr.Mixed) parts.Add(Localizer.Ref(o.CoreInstr == CpuInstr.Simd ? "stress_opt.instr_simd" : "stress_opt.instr_integer"));
                    break;
                case StressStageKind.Ram:
                case StressStageKind.CpuRam:
                    parts.Add(Localizer.Ref(RamPresetKey(o.RamPreset)));
                    if (o.RamPreset == RamPreset.BitFade) parts.Add(Localizer.Ref("stress_opt.bitfade_wait", o.BitFadeMinutes));
                    parts.Add(Localizer.Ref("stress_opt.percent_ram", o.RamPercent));
                    break;
                case StressStageKind.Linpack:
                    parts.Add(Localizer.Ref("stress_opt.percent_ram", o.LinpackPercent));
                    if (o.LinpackAllThreads) parts.Add(Localizer.Ref("stress_opt.all_threads"));
                    break;
                case StressStageKind.GpuCompute:
                    if (o.GpuMode == GpuLoadMode.Switch) parts.Add(Localizer.Ref("stress_opt.gpu_switch", o.GpuIntensity1, o.GpuIntensity2, o.GpuSwitchMs));
                    else if (o.GpuMode == GpuLoadMode.Variable) parts.Add(Localizer.Ref("stress_opt.gpu_variable", Math.Min(o.GpuIntensity1, o.GpuIntensity2), Math.Max(o.GpuIntensity1, o.GpuIntensity2), o.GpuStep, o.GpuStepSec));
                    else if (o.GpuIntensity1 < 100) parts.Add(Localizer.Ref("stress_opt.gpu_steady", o.GpuIntensity1));
                    break;
                case StressStageKind.Vram:
                    if (o.VramPercent != 80) parts.Add(Localizer.Ref("stress_opt.percent_vram", o.VramPercent));
                    break;
                case StressStageKind.Disk:
                    parts.Add(StressPlanner.DriveOf(o.DiskDrive));
                    break;
            }
            return string.Join(" · ", parts);
        }

        /// <summary>"Large data set (2.0 GB)" — the data set name with the memory it works over.</summary>
        public static string DataSetLabel(CpuDataSet ds, long bytes)
        {
            string name = Localizer.S(ds == CpuDataSet.Large ? "stress_opt.dataset_large" : ds == CpuDataSet.Medium ? "stress_opt.dataset_medium" : "stress_opt.dataset_small");
            return name + " (" + (bytes >= (1L << 30) ? Gb(bytes) : Size(bytes)) + ")";
        }

        public static string Gb(double bytes) { return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.0") + " " + Localizer.S("stress_text.gb"); }
        /// <summary>Mo below 1 GB, Go above (for error positions).</summary>
        public static string Size(double bytes) { return bytes < (1L << 30) ? (bytes / (1024.0 * 1024.0)).ToString("N0") + " " + Localizer.S("stress_text.mb") : Gb(bytes); }
        /// <summary>Sizes below 1 MB in KB (cache sizes), otherwise <see cref="Size"/>.</summary>
        public static string SmallSize(double bytes) { return bytes < (1L << 20) ? (bytes / 1024.0).ToString("N0") + " " + Localizer.S("stress_text.kb") : Size(bytes); }

        public static string MbPerSec(double mb) { return mb.ToString("N0") + " " + Localizer.S("stress_text.mb_s"); }

        /// <summary>
        /// RAM coverage (100 = all tested memory verified once): a percentage until the first full pass, then a
        /// multiple ("1 213 ×" rather than "121 327 %", which is what a long run reaches on fast memory).
        /// </summary>
        public static string CoverageValue(double percent)
        {
            if (percent <= 0) return "—";
            if (percent < 100) return percent.ToString("N0") + " %";
            double times = percent / 100.0;
            return times.ToString(times < 10 ? "N1" : "N0") + " ×";
        }
    }
}
