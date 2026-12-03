using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WinCrashDoctor.Stress
{
    /// <summary>What one stage engine can see and do while it runs.</summary>
    internal sealed class StageContext
    {
        private readonly StressRunner _runner;
        private readonly Action<StressSample> _emit;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly object _lock = new object();
        private readonly List<LiveEvent> _events = new List<LiveEvent>();

        public StressStage Stage;
        public int Index, Count;
        public double RunOffsetSec, RunTotalSec;
        public CpuClockSensor Cpu;
        public GpuSensor Gpu;
        public CpuTempFeed CpuTemp;
        public Func<OpenClDevice> GpuDevice;
        public StressSettings Settings = new StressSettings();
        public volatile bool Abort;
        /// <summary>Set by the thermal watchdog: which part overheated (stage stopped), and its temperature.</summary>
        public volatile OverheatPart Overheat;
        public double OverheatTempC;
        /// <summary>Name of the sensor that tripped the watchdog ("GPU Hot Spot"…), null for the main temperature.</summary>
        public string OverheatSensor;
        private StressOptions _opt;

        public StageContext(StressRunner runner, Action<StressSample> emit)
        {
            _runner = runner;
            _emit = emit;
        }

        /// <summary>Options of the stage (defaults when it has none).</summary>
        public StressOptions Opt { get { return _opt ?? (_opt = Stage.Options); } }

        public double Elapsed { get { return _sw.Elapsed.TotalSeconds; } }
        public bool UserStopped { get { return _runner.StopRequested; } }
        public bool TimeUp { get { return Elapsed >= Stage.DurationSec; } }
        public bool ShouldStop { get { return UserStopped || Abort || TimeUp; } }

        /// <summary>Sleeps, but wakes up early when the user stops the test.</summary>
        public void Sleep(int ms)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (!UserStopped && !Abort)
            {
                int left = (int)(end - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0) break;
                Thread.Sleep(Math.Min(100, left));
            }
        }

        public void AddEvents(IEnumerable<LiveEvent> evs) { lock (_lock) _events.AddRange(evs); }
        public List<LiveEvent> Events { get { lock (_lock) return _events.ToList(); } }
        public int EventCount { get { lock (_lock) return _events.Count; } }

        // ---------------- CPU temperature (PawnIO through LibreHardwareMonitor)
        public double CpuTempValue { get { return CpuTemp != null && CpuTemp.State == CpuTempState.Live ? CpuTemp.TempC : double.NaN; } }

        public string CpuTempText { get { double t = CpuTempValue; return double.IsNaN(t) ? StressText.NotAvailable : t.ToString("0") + " °C"; } }

        /// <summary>"Max 81 °C · 88 W" when live, otherwise why there is no reading.</summary>
        public string CpuTempSub
        {
            get
            {
                if (CpuTemp == null) return StressText.CpuTempState(CpuTempState.Off);
                if (CpuTemp.State != CpuTempState.Live) return StressText.CpuTempState(CpuTemp.State);
                return StressText.Max + " " + CpuTemp.PeakTempC.ToString("0") + " °C" + (double.IsNaN(CpuTemp.PowerW) ? "" : " · " + CpuTemp.PowerW.ToString("0") + " W");
            }
        }

        public StressTile CpuTempTile()
        {
            double t = CpuTempValue;
            return StressTile.Make(StressText.CpuTemp, CpuTempText, CpuTempSub, double.IsNaN(t) ? 0 : (t >= Settings.CpuCritC - 5 ? 2 : 0));
        }

        /// <summary>" Max CPU temperature: 81 °C." (localized) for the stage summary (empty without a reading).</summary>
        public string CpuTempSummary
        {
            get
            {
                if (CpuTemp == null || double.IsNaN(CpuTemp.PeakTempC)) return "";
                return string.Format(Localizer.S("stress_runner.peak_c"),
                                     StressText.CpuTemp, CpuTemp.PeakTempC.ToString("0"));
            }
        }

        public StressTile ErrorTile(int ownErrors)
        {
            List<LiveEvent> all = Events;
            List<LiveEvent> hard = all.Where(e => !e.WarningOnly).ToList();
            int ev = hard.Count;
            int n = ownErrors + ev;
            if (n == 0 && all.Count > 0) // only warnings (corrected WHEA, another disk…): shown, not counted as errors
                return StressTile.Make(StressText.Errors, "0", all.Last().ToString(), 0);
            string sub = n == 0
                ? Localizer.S("stress_runner.results_log")
                : (ev > 0 ? hard.Last().ToString() : Localizer.S("stress_runner.wrong_results"));
            return StressTile.Make(StressText.Errors, n.ToString(), sub, n == 0 ? 1 : 2);
        }

        public void Publish(string status, StressTile[] tiles, double s1, double s2, string legend = null)
        {
            if (_emit == null) return;
            double el = Math.Min(Elapsed, Stage.DurationSec);
            int errors = 0;
            if (tiles != null && tiles.Length > 3) int.TryParse(tiles[3].Value, out errors);
            _emit(new StressSample
            {
                StageIndex = Index,
                StageCount = Count,
                Kind = Stage.Kind,
                StageName = StressText.StageName(Stage.Kind),
                Status = status,
                StageElapsedSec = el,
                StageTotalSec = Stage.DurationSec,
                RunElapsedSec = RunOffsetSec + el,
                RunTotalSec = RunTotalSec,
                Tiles = tiles,
                Series1 = s1,
                Series2 = s2,
                Legend = legend,
                Errors = errors
            });
        }

        public void Log(string line) { Log(line, false); }

        /// <summary>A log line that reports an error (the page can play the error sound).</summary>
        public void LogError(string line) { Log(line, true); }

        private void Log(string line, bool error)
        {
            if (_emit != null)
                _emit(new StressSample
                {
                    StageIndex = Index, StageCount = Count, Kind = Stage.Kind, StageName = StressText.StageName(Stage.Kind),
                    LogLine = line, LogIsError = error, Series1 = double.NaN, Series2 = double.NaN
                });
        }
    }

    /// <summary>Highest / lowest key sensor values seen during one stage (for the results and the report).</summary>
    internal sealed class PeakTracker
    {
        private readonly object _lock = new object();
        private SensorValue _cpuT, _cpuW, _gpuT, _hot, _mem, _gpuW, _dimm, _ssd;
        private SensorValue _vMin, _vMax, _r12Min, _r12Max;

        public void Sample(SensorHub hub, GpuSensor gpu, bool disk)
        {
            SensorValue cpuT = hub.CpuTemp, cpuW = hub.CpuPower, v = hub.CpuVcore, gT = hub.GpuTemp, hot = hub.GpuHotSpot,
                        mem = hub.GpuMemTemp, gW = hub.GpuPower, r12 = hub.Rail12V, dimm = hub.HottestDimm, ssd = disk ? hub.HottestDrive : null;
            if (gT == null && gpu != null && !double.IsNaN(gpu.TempC))
                gT = new SensorValue { Kind = SensorKind.Temperature, Name = "GPU", Value = gpu.TempC };
            if (gW == null && gpu != null && !double.IsNaN(gpu.PowerW))
                gW = new SensorValue { Kind = SensorKind.Power, Name = "GPU", Value = gpu.PowerW };
            lock (_lock)
            {
                Max(ref _cpuT, cpuT); Max(ref _cpuW, cpuW); Max(ref _gpuT, gT); Max(ref _hot, hot); Max(ref _mem, mem);
                Max(ref _gpuW, gW); Max(ref _dimm, dimm); Max(ref _ssd, ssd);
                Max(ref _vMax, v); Min(ref _vMin, v); Max(ref _r12Max, r12); Min(ref _r12Min, r12);
            }
        }

        private static void Max(ref SensorValue keep, SensorValue v)
        {
            if (v != null && !double.IsNaN(v.Value) && (keep == null || v.Value > keep.Value)) keep = v;
        }

        private static void Min(ref SensorValue keep, SensorValue v)
        {
            if (v != null && !double.IsNaN(v.Value) && (keep == null || v.Value < keep.Value)) keep = v;
        }

        public List<string> Lines()
        {
            var l = new List<string>();
            lock (_lock)
            {
                Action<string, SensorValue> max = (label, s) => { if (s != null) l.Add(Localizer.Ref("stress_peaks.max", label, s.Format(s.Value))); };
                Action<string, SensorValue, SensorValue> range = (label, lo, hi) =>
                {
                    if (lo != null && hi != null) l.Add(Localizer.Ref("stress_peaks.range", label, lo.Format(lo.Value), hi.Format(hi.Value)));
                };
                max("CPU", _cpuT);
                max("CPU", _cpuW);
                range("Vcore", _vMin, _vMax);
                max("GPU", _gpuT);
                max("GPU hot spot", _hot);
                max("GPU memory", _mem);
                max("GPU", _gpuW);
                range("+12V", _r12Min, _r12Max);
                max("DIMM", _dimm);
                max("SSD", _ssd);
            }
            return l;
        }

        /// <summary>Lowest 12 V rail reading (NaN without a motherboard sensor).</summary>
        public double Min12V { get { lock (_lock) return _r12Min != null ? _r12Min.Value : double.NaN; } }
    }

    /// <summary>What the page shows before a run (detected once, in the background).</summary>
    public sealed class StressCapabilities
    {
        public int Cores, Threads;
        public string Simd;
        public string Hybrid;
        public long L2Bytes, L3Bytes;
        public string GpuName;
        public long GpuMemBytes;
        public string GpuSensor;
        public ulong RamAvailBytes, RamTotalBytes;
        public string Drive;
        public bool PawnIo;
        public bool IsAdmin;
        public long DiskFreeBytes;
    }

    /// <summary>Runs a plan stage by stage, watches the Windows log and the sensors, and records the outcome.</summary>
    public sealed class StressRunner
    {
        private volatile bool _stop;
        public bool IsRunning { get; private set; }
        public bool StopRequested { get { return _stop; } }

        public void RequestStop() { _stop = true; }

        public Task<StressRunRecord> RunAsync(StressPlan plan, Action<StressSample> onSample, bool fullSensors = false, StressSettings settings = null)
        {
            _stop = false;
            IsRunning = true;
            StressSettings s = (settings ?? StressSettings.Current).Sanitized();
            return Task.Run(() =>
            {
                try { return Run(plan, onSample, fullSensors, s); }
                finally { IsRunning = false; }
            });
        }

        private volatile PeakTracker _tracker;
        private volatile string _stageLabel = "";
        private volatile bool _diskStage;

        private StressRunRecord Run(StressPlan plan, Action<StressSample> emit, bool fullSensors, StressSettings settings)
        {
            var record = new StressRunRecord
            {
                Time = DateTime.Now,
                Plan = plan.Kind,
                PlanName = StressText.PlanName(plan.Kind),
                Level = plan.Level.HasValue ? (int)plan.Level.Value : -1,
                Stages = new List<StressStageResult>()
            };
            bool needsGpu = plan.UsesGpu || plan.Uses(StressStageKind.Monitor);
            OpenClDevice device = null;
            bool deviceTried = false;
            bool gpuDriverDown = false;
            bool haltedOnError = false;
            double offset = 0;
            SensorHub hub = SensorHub.Instance;
            StressRunningMarker marker = null;
            var markerWatch = Stopwatch.StartNew();

            Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED); // no sleep mid-test (same thread clears it)
            SensorHub.Lease lease = hub.Acquire(false);
            SensorCsv csv = settings.RecordCsv ? SensorCsv.Start() : null;
            if (csv != null) record.SensorLog = csv.Path;
            GpuSensor gpuForTick = null;
            Action onTick = () =>
            {
                try
                {
                    if (csv != null) csv.Write(hub.Snapshot(), _stageLabel);
                    PeakTracker t = _tracker;
                    if (t != null) t.Sample(hub, gpuForTick, _diskStage);
                    // The last readings survive a crash: refreshed in the running marker every 5 s.
                    StressRunningMarker m = marker;
                    if (m != null && markerWatch.ElapsedMilliseconds >= 5000)
                    {
                        markerWatch.Restart();
                        m.LastSensors = hub.KeyLines();
                        m.LastSensorsTime = DateTime.Now;
                        History.SaveStressMarker(m);
                    }
                }
                catch (Exception ex) { Log.Warn(ex); }
            };
            hub.Ticked += onTick;
            try
            {
                using (var cpu = new CpuClockSensor())
                using (var gpu = new GpuSensor())
                {
                    if (needsGpu) gpu.Start();
                    gpuForTick = gpu;
                    CpuTempFeed temp = fullSensors ? CpuTempFeed.Start() : null;
                    Func<OpenClDevice> getDevice = () =>
                    {
                        if (!deviceTried) { deviceTried = true; device = OpenClDevice.TryOpen(); }
                        return device;
                    };

                    try
                    {
                        for (int i = 0; i < plan.Stages.Count; i++)
                        {
                            StressStage st = plan.Stages[i];
                            if (_stop || haltedOnError) { record.Stages.Add(StressAdvice.NotRun(st.Kind, st.Variant)); continue; }
                            bool gpuStage = StressStage.IsGpu(st.Kind);
                            if (gpuStage && gpuDriverDown) { record.Stages.Add(StressAdvice.SkippedAfterDriverReset(st.Kind, st.Variant)); offset += st.DurationSec; continue; }

                            marker = new StressRunningMarker
                            {
                                Started = record.Time,
                                Plan = plan.Kind,
                                Level = record.Level,
                                StageIndex = i,
                                StageCount = plan.Stages.Count,
                                Stage = st.Kind,
                                Variant = st.Variant,
                                StageStarted = DateTime.Now,
                                Done = record.Stages.ToList(),
                                SensorLog = record.SensorLog,
                                LastSensors = hub.KeyLines(),
                                LastSensorsTime = DateTime.Now
                            };
                            History.SaveStressMarker(marker);

                            var ctx = new StageContext(this, emit)
                            {
                                Stage = st,
                                Index = i,
                                Count = plan.Stages.Count,
                                RunOffsetSec = offset,
                                RunTotalSec = plan.TotalSec,
                                Cpu = cpu,
                                Gpu = gpu,
                                CpuTemp = temp,
                                GpuDevice = getDevice,
                                Settings = settings
                            };
                            gpu.ResetPeaks();
                            if (temp != null) temp.ResetPeak();
                            var tracker = new PeakTracker();
                            _diskStage = st.Kind == StressStageKind.Disk;
                            _stageLabel = StressText.StageName(st.Kind) + (string.IsNullOrEmpty(st.Variant) ? "" : " (" + Localizer.RenderEn(st.Variant) + ")");
                            _tracker = tracker;
                            StressStageResult res = RunStage(ctx);
                            _tracker = null;
                            res.DurationSec = Math.Round(ctx.Elapsed);
                            res.Variant = st.Variant;
                            res.Peaks = tracker.Lines();
                            StressAdvice.CheckRail(ctx, res, tracker.Min12V);
                            record.Stages.Add(res);
                            if (gpuStage && res.Outcome == StressOutcome.Failed && res.FixIds != null && res.FixIds.Contains("tdr")) gpuDriverDown = true;
                            if (settings.StopOnError && res.Outcome == StressOutcome.Failed) haltedOnError = true;
                            offset += st.DurationSec;
                        }
                    }
                    finally
                    {
                        marker = null;
                        if (device != null) device.Dispose();
                        if (temp != null) temp.Dispose();
                    }
                }
            }
            finally
            {
                hub.Ticked -= onTick;
                if (csv != null) csv.Dispose();
                lease.Dispose();
                // Always undone, even if something above throws: otherwise the PC could never sleep again until the
                // app exits, and the next launch would report a false "crashed / abandoned during the test".
                Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
                try { History.ClearStressMarker(); } catch (Exception ex) { Log.Warn(ex); }
            }

            record.Completed = !_stop && !haltedOnError;
            History.AddStressRun(record);
            return record;
        }

        private StressStageResult RunStage(StageContext ctx)
        {
            StressStageKind kind = ctx.Stage.Kind;
            var watch = new EventWatch(DateTime.Now.AddSeconds(-1), kind == StressStageKind.Disk ? ctx.Opt.DiskDrive : null);
            bool gpuStage = StressStage.IsGpu(kind);
            bool monitor = kind == StressStageKind.Monitor;
            double cpuCut = ctx.Settings.CpuCritC, gpuCut = ctx.Settings.GpuCritC;
            SensorHub hub = SensorHub.Instance;

            int hotCpuSec = 0, hotGpuSec = 0;
            object thermalLock = new object();
            using (var timer = new Timer(_ =>
            {
                // Thermal safety net: stop the stage when a part stays this hot. Modern CPUs and GPUs throttle and
                // eventually shut down on their own; this stops the load first and tells the user why. The GPU also
                // trips on its hot spot (cutoff + 15 °C) or its memory junction (108 °C) when those sensors exist.
                lock (thermalLock)
                {
                    double cpuT = StressFaults.HotCpuC > 0 ? StressFaults.HotCpuC : ctx.CpuTempValue;
                    double gpuT = ctx.Gpu != null ? ctx.Gpu.TempC : double.NaN;
                    string gpuSensor = null;
                    if (double.IsNaN(gpuT)) { SensorValue g = hub.GpuTemp; if (g != null) gpuT = g.Value; }
                    SensorValue hot = hub.GpuHotSpot, mem = hub.GpuMemTemp;
                    bool gpuHot = !double.IsNaN(gpuT) && gpuT >= gpuCut;
                    if (!gpuHot && hot != null && hot.Value >= gpuCut + 15) { gpuHot = true; gpuT = hot.Value; gpuSensor = hot.Name; }
                    if (!gpuHot && mem != null && mem.Value >= 108) { gpuHot = true; gpuT = mem.Value; gpuSensor = mem.Name; }
                    hotCpuSec = !double.IsNaN(cpuT) && cpuT >= cpuCut ? hotCpuSec + WatchPeriodSec : 0;
                    hotGpuSec = gpuHot ? hotGpuSec + WatchPeriodSec : 0;
                    if (ctx.Overheat == OverheatPart.None && (hotCpuSec >= OverheatSustainSec || hotGpuSec >= OverheatSustainSec))
                    {
                        bool cpu = hotCpuSec >= OverheatSustainSec;
                        ctx.OverheatTempC = cpu ? cpuT : gpuT;
                        ctx.OverheatSensor = cpu ? null : gpuSensor;
                        ctx.Overheat = cpu ? OverheatPart.Cpu : OverheatPart.Gpu;
                        ctx.LogError(StressAdvice.OverheatLog(ctx.Overheat, ctx.OverheatTempC));
                        ctx.Abort = true;
                    }
                }

                var evs = watch.Poll();
                if (evs.Count == 0) return;
                ctx.AddEvents(evs);
                string prefix = Localizer.S("stress_runner.windows");
                foreach (var e in evs)
                {
                    if (e.WarningOnly) ctx.Log(prefix + e);
                    else ctx.LogError(prefix + e);
                }
                // Errors tied to what is being tested end the stage right away. Warning-only events (corrected WHEA,
                // a disk event about another disk) are recorded and reported, but the stage keeps running. The
                // "monitoring only" stage never stops on its own: it records until the end.
                if (!monitor && evs.Any(e => !e.WarningOnly
                              && ((e.Kind == LiveEventKind.Whea && ctx.Settings.StopOnWhea)
                                  || (e.Kind == LiveEventKind.GpuDriver && gpuStage)
                                  || (e.Kind == LiveEventKind.Disk && kind == StressStageKind.Disk))))
                    ctx.Abort = true;
            }, null, WatchPeriodSec * 1000, WatchPeriodSec * 1000))
            {
                StressStageResult res;
                try
                {
                    switch (kind)
                    {
                        case StressStageKind.CpuAllCore: res = CpuStress.RunAllCore(ctx); break;
                        case StressStageKind.CpuPerCore: res = CpuStress.RunPerCore(ctx); break;
                        case StressStageKind.GpuCompute: res = GpuStress.RunCompute(ctx); break;
                        case StressStageKind.Vram: res = GpuStress.RunVram(ctx); break;
                        case StressStageKind.Transient: res = GpuStress.RunTransient(ctx); break;
                        case StressStageKind.Power: res = GpuStress.RunPower(ctx); break;
                        case StressStageKind.Ram:
                        case StressStageKind.CpuRam: res = RamStress.Run(ctx); break;
                        case StressStageKind.Linpack: res = LinpackStress.Run(ctx); break;
                        case StressStageKind.Monitor: res = MonitorStage.Run(ctx); break;
                        default: res = DiskStress.Run(ctx); break;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn(ex);
                    res = StressAdvice.InternalError(ctx, ex);
                }
                ctx.AddEvents(watch.Poll());
                if (ctx.Overheat != OverheatPart.None) res = StressAdvice.Overheated(ctx, res);
                return StressAdvice.MergeEvents(ctx, res, ctx.Events);
            }
        }

        /// <summary>
        /// Default thermal cutoffs (Settings › Stability test can change them). CPU: 100 °C (Ryzen 7000/9000 run at
        /// 95 °C by design under load, Intel throttles at 100 °C). GPU: 95 °C on the reported GPU temperature (NVIDIA /
        /// AMD edge sensor; the hot spot trips 15 °C higher). Held for 15 s.
        /// </summary>
        internal const double CpuCutoffC = 100, GpuCutoffC = 95;
        internal const int OverheatSustainSec = 15;
        private const int WatchPeriodSec = 2;

        /// <summary>
        /// Called at startup: if the marker of a running test is still there, the PC went down during that stage.
        /// Returns the reconstructed record (also saved in the history), or null.
        /// </summary>
        public static StressRunRecord RecoverInterrupted()
        {
            StressRunningMarker m = History.PeekStressMarker();
            if (m == null) return null;
            if (Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName).Length > 1) return null; // another instance may be testing
            var stages = (m.Done ?? new List<StressStageResult>()).ToList();
            StressStageResult last = CrashedAfter(History.Local(m.StageStarted)) ? StressAdvice.Interrupted(m.Stage) : StressAdvice.Abandoned(m.Stage);
            last.Variant = m.Variant;
            if (m.LastSensors != null && m.LastSensors.Count > 0)
            {
                last.LastSensors = new List<string> { Localizer.Ref("stress_runner.last_sensors_at", History.Local(m.LastSensorsTime).ToString("HH:mm:ss", CultureInfo.InvariantCulture)) };
                last.LastSensors.AddRange(m.LastSensors);
            }
            stages.Add(last);
            var rec = new StressRunRecord
            {
                Time = History.Local(m.Started),
                Plan = m.Plan,
                PlanName = StressText.PlanName(m.Plan),
                Level = m.Level,
                SensorLog = m.SensorLog,
                Completed = false,
                Stages = stages
            };
            History.ClearStressMarker();
            History.AddStressRun(rec);
            return rec;
        }

        /// <summary>Unexpected shutdown (Kernel-Power 41, EventLog 6008) or blue screen (WER 1001) since the stage started?</summary>
        private static bool CrashedAfter(DateTime t)
        {
            try
            {
                string utc = t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000Z", CultureInfo.InvariantCulture);
                string xpath = "*[System[(EventID=41 or EventID=6008 or EventID=1001) and TimeCreated[@SystemTime >= '" + utc + "']]]";
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, xpath)))
                {
                    System.Diagnostics.Eventing.Reader.EventRecord rec;
                    while ((rec = r.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            string p = rec.ProviderName ?? "";
                            if ((rec.Id == 41 && p.IndexOf("Kernel-Power", StringComparison.OrdinalIgnoreCase) >= 0)
                                || (rec.Id == 6008 && p.IndexOf("EventLog", StringComparison.OrdinalIgnoreCase) >= 0)
                                || (rec.Id == 1001 && p.IndexOf("WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) >= 0))
                                return true;
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Warn(ex); }
            return false;
        }

        public static StressCapabilities Probe()
        {
            var c = new StressCapabilities
            {
                Cores = StressPlanner.PhysicalCores,
                Threads = Environment.ProcessorCount,
                Simd = CpuWork.SimdLabel,
                Hybrid = Topology.HybridLabel,
                L2Bytes = Topology.L2,
                L3Bytes = Topology.HasL3 ? Topology.L3 : 0,
                RamAvailBytes = Native.AvailablePhys(),
                RamTotalBytes = Native.TotalPhys(),
                Drive = StressPlanner.TestDrive,
                PawnIo = CpuTempReader.PawnIoInstalled,
                IsAdmin = Elevation.IsAdministrator()
            };
            try { c.DiskFreeBytes = new System.IO.DriveInfo(c.Drive).AvailableFreeSpace; } catch { }
            using (var dev = OpenClDevice.TryOpen())
            {
                if (dev != null && dev.Ready) { c.GpuName = dev.Name; c.GpuMemBytes = dev.GlobalMem; }
            }
            if (GpuSensor.NvidiaSmiPath != null) c.GpuSensor = "nvidia-smi";
            else if (AmdAdl.Exists) c.GpuSensor = "AMD ADL";
            return c;
        }
    }
}
