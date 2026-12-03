using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using LibreHardwareMonitor.Hardware;

namespace WinCrashDoctor.Stress
{
    public enum SensorKind { Temperature = 0, Voltage = 1, Power = 2, Current = 3, Fan = 4, Clock = 5, Load = 6, Data = 7, Throughput = 8, Other = 9 }

    /// <summary>Driver-backed ("full") sensors: CPU temperatures and voltages, motherboard Super I/O, DIMM temperatures…</summary>
    public enum FullSensorState { None, Starting, Live, NoPawnIo, Declined, Unavailable }

    /// <summary>One sensor with its running statistics (since the hub started or the last reset).</summary>
    public sealed class SensorValue
    {
        public string Id, Hardware, HwType, Name, Unit;
        public SensorKind Kind;
        public double Value = double.NaN, Min = double.NaN, Max = double.NaN, Sum;
        public long Count;
        internal bool FromHelper;
        internal long Tick;

        public double Avg { get { return Count > 0 ? Sum / Count : double.NaN; } }
        public string Label { get { return Hardware + " · " + Name; } }

        internal void Push(double v)
        {
            Value = v;
            if (double.IsNaN(v) || double.IsInfinity(v)) return;
            if (double.IsNaN(Min) || v < Min) Min = v;
            if (double.IsNaN(Max) || v > Max) Max = v;
            Sum += v;
            Count++;
        }

        internal void Reset() { Min = Max = Value; Sum = double.IsNaN(Value) ? 0 : Value; Count = double.IsNaN(Value) ? 0 : 1; }

        public SensorValue Copy() { return (SensorValue)MemberwiseClone(); }

        /// <summary>"74.5 °C", "1.284 V", "1 450 RPM"… (invariant digits, so logs read the same in every language).</summary>
        public string Format(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "—";
            switch (Kind)
            {
                case SensorKind.Voltage: return v.ToString(Math.Abs(v) < 10 ? "0.000" : "0.00", CultureInfo.InvariantCulture) + " V";
                case SensorKind.Current: return v.ToString("0.00", CultureInfo.InvariantCulture) + " A";
                case SensorKind.Power: return v.ToString(v < 100 ? "0.0" : "0", CultureInfo.InvariantCulture) + " W";
                case SensorKind.Temperature: return v.ToString("0.0", CultureInfo.InvariantCulture) + " °C";
                case SensorKind.Fan: return v.ToString("0", CultureInfo.InvariantCulture) + " RPM";
                case SensorKind.Clock: return v.ToString("0", CultureInfo.InvariantCulture) + " MHz";
                case SensorKind.Load: return v.ToString("0.0", CultureInfo.InvariantCulture) + " %";
                case SensorKind.Throughput: return (v / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
                default: return v.ToString(Math.Abs(v) < 10 ? "0.00" : "0.0", CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(Unit) ? "" : " " + Unit);
            }
        }
    }

    /// <summary>
    /// Every sensor LibreHardwareMonitor can read, shared by the Monitoring tab and the stress runs.
    /// Without the driver (no PawnIO or not administrator) it reads what needs no driver: GPU (NVAPI / ADL / D3D),
    /// memory use, CPU load, drives. "Full" sensors (CPU temperatures and voltages, motherboard Super I/O voltages,
    /// fans and temperatures, DIMM temperatures…) need the signed PawnIO driver and administrator rights: read
    /// in-process when the app is elevated, otherwise by a small elevated helper (one UAC prompt) that streams the
    /// whole sensor tree through a randomly named pipe and exits with the last user of the full sensors.
    /// </summary>
    public sealed class SensorHub
    {
        public static readonly SensorHub Instance = new SensorHub();

        private readonly object _lock = new object();
        private readonly Dictionary<string, SensorValue> _values = new Dictionary<string, SensorValue>();
        private readonly List<string> _order = new List<string>();
        private volatile Computer _computer;
        private bool _computerFull;
        private Timer _timer;
        private int _leases, _fullLeases;
        /// <summary>
        /// Serializes every LibreHardwareMonitor call of this process (open, refresh, close). Two Computer instances
        /// touching the same drivers at once (a close on a worker thread while the next user opens a new one) crashed
        /// the process with an access violation.
        /// </summary>
        private readonly object _lhm = new object();
        private NamedPipeServerStream _pipe;
        private volatile bool _helperLive;
        private volatile FullSensorState _full = FullSensorState.None;
        private long _tick;

        /// <summary>Raised after every refresh (about once per second), on a worker thread.</summary>
        public event Action Ticked;

        public FullSensorState Full { get { return _full; } }
        public bool Running { get { lock (_lock) return _leases > 0; } }
        public long TickCount { get { return Interlocked.Read(ref _tick); } }

        public sealed class Lease : IDisposable
        {
            private SensorHub _hub;
            private readonly bool _full;
            internal Lease(SensorHub hub, bool full) { _hub = hub; _full = full; }
            public void Dispose()
            {
                SensorHub h = Interlocked.Exchange(ref _hub, null);
                if (h != null) h.Release(_full);
            }
        }

        /// <summary>Starts reading (or joins the running reader). <paramref name="full"/> also asks for the driver-backed sensors.</summary>
        public Lease Acquire(bool full)
        {
            lock (_lock)
            {
                _leases++;
                if (_leases == 1) StartPolling();
                if (full)
                {
                    _fullLeases++;
                    if (_fullLeases == 1) StartFull();
                }
            }
            return new Lease(this, full);
        }

        private void Release(bool full)
        {
            lock (_lock)
            {
                if (full && _fullLeases > 0)
                {
                    _fullLeases--;
                    if (_fullLeases == 0) StopHelper();
                }
                if (_leases > 0)
                {
                    _leases--;
                    if (_leases == 0) StopPolling();
                }
            }
        }

        // ==================== In-process reading ====================
        private void StartPolling()
        {
            bool admin = Elevation.IsAdministrator();
            OpenComputer(admin && CpuTempReader.PawnIoInstalled);
            _timer = new Timer(_ => Poll(), null, 0, 1000);
        }

        private void StopPolling()
        {
            try { if (_timer != null) _timer.Dispose(); } catch { }
            _timer = null;
            StopHelper();
            CloseComputer();
            _full = FullSensorState.None;
            _values.Clear();
            _order.Clear();
        }

        private void OpenComputer(bool full)
        {
            CloseComputer();
            lock (_lhm)
            try
            {
                var c = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = true,
                    IsStorageEnabled = true,
                    IsBatteryEnabled = true,
                    IsMotherboardEnabled = full,
                    IsControllerEnabled = full,
                    IsPsuEnabled = full
                };
                c.Open();
                _computer = c;
                _computerFull = full;
            }
            catch (Exception ex) { Log.Warn(ex); _computer = null; }
        }

        private void CloseComputer()
        {
            // Waits for a refresh in progress: never closed while LibreHardwareMonitor is still reading.
            lock (_lhm)
            {
                Computer c = _computer;
                _computer = null;
                if (c == null) return;
                try { c.Close(); } catch (Exception ex) { Log.Warn(ex); }
            }
        }

        private void StartFull()
        {
            if (!CpuTempReader.PawnIoInstalled) { _full = FullSensorState.NoPawnIo; return; }
            if (Elevation.IsAdministrator())
            {
                if (!_computerFull) OpenComputer(true);
                _full = _computer != null ? FullSensorState.Live : FullSensorState.Unavailable;
                return;
            }
            StartHelper();
        }

        private void Poll()
        {
            // Skipped while another refresh (slow SMART read), an open or a close is in progress.
            if (!Monitor.TryEnter(_lhm)) return;
            List<RawReading> batch = null;
            try
            {
                Computer c = _computer;
                if (c == null || _helperLive) return; // the elevated helper feeds the whole tree meanwhile
                batch = new List<RawReading>();
                foreach (IHardware hw in c.Hardware.ToList())
                    Collect(hw, batch);
            }
            catch (Exception ex) { Log.Warn(ex); batch = null; }
            finally { Monitor.Exit(_lhm); }
            if (batch != null) { try { Commit(batch, false); } catch (Exception ex) { Log.Warn(ex); } }
        }

        internal struct RawReading
        {
            public string Id, HwType, Hardware, Type, Name;
            public double Value;
        }

        private static void Collect(IHardware hw, List<RawReading> batch)
        {
            try { hw.Update(); } catch (Exception ex) { Log.Warn(ex); return; }
            foreach (ISensor s in hw.Sensors)
            {
                if (!s.Value.HasValue) continue;
                batch.Add(new RawReading
                {
                    Id = s.Identifier.ToString(),
                    HwType = hw.HardwareType.ToString(),
                    Hardware = hw.Name,
                    Type = s.SensorType.ToString(),
                    Name = s.Name,
                    Value = s.Value.Value
                });
            }
            foreach (IHardware sub in hw.SubHardware) Collect(sub, batch);
        }

        private void Commit(List<RawReading> batch, bool fromHelper)
        {
            long tick = Interlocked.Increment(ref _tick);
            lock (_lock)
            {
                foreach (RawReading r in batch)
                {
                    SensorValue v;
                    if (!_values.TryGetValue(r.Id, out v))
                    {
                        string unit;
                        v = new SensorValue
                        {
                            Id = r.Id,
                            HwType = r.HwType,
                            Hardware = r.Hardware,
                            Name = r.Name,
                            Kind = KindOf(r.Type, out unit),
                            Unit = unit
                        };
                        _values[r.Id] = v;
                        _order.Add(r.Id);
                    }
                    v.FromHelper = fromHelper;
                    v.Tick = tick;
                    v.Push(r.Type == "SmallData" ? r.Value / 1024.0 : r.Value);
                }
                // Sensors that stopped reporting (helper ended, device removed) are dropped after 10 ticks.
                if (tick % 10 == 0)
                {
                    var stale = _order.Where(id => tick - _values[id].Tick > 10).ToList();
                    foreach (string id in stale) { _values.Remove(id); _order.Remove(id); }
                }
            }
            Action t = Ticked;
            if (t != null) { try { t(); } catch (Exception ex) { Log.Warn(ex); } }
        }

        private static SensorKind KindOf(string type, out string unit)
        {
            unit = "";
            switch (type)
            {
                case "Temperature": return SensorKind.Temperature;
                case "Voltage": return SensorKind.Voltage;
                case "Power": return SensorKind.Power;
                case "Current": return SensorKind.Current;
                case "Fan": return SensorKind.Fan;
                case "Clock": return SensorKind.Clock;
                case "Load":
                case "Control":
                case "Level": return SensorKind.Load;
                case "Data":
                case "SmallData": unit = "GB"; return SensorKind.Data;
                case "Throughput": return SensorKind.Throughput;
                case "Frequency": unit = "Hz"; return SensorKind.Other;
                case "Flow": unit = "L/h"; return SensorKind.Other;
                case "Energy": unit = "mWh"; return SensorKind.Other;
                case "Noise": unit = "dBA"; return SensorKind.Other;
                default: return SensorKind.Other;
            }
        }

        // ==================== Snapshot & statistics ====================
        public List<SensorValue> Snapshot()
        {
            lock (_lock) return _order.Select(id => _values[id].Copy()).ToList();
        }

        public void ResetStats()
        {
            lock (_lock) foreach (SensorValue v in _values.Values) v.Reset();
        }

        private SensorValue Best(Func<SensorValue, bool> where, Func<SensorValue, double> rank = null)
        {
            lock (_lock)
            {
                IEnumerable<SensorValue> q = _values.Values.Where(v => !double.IsNaN(v.Value) && where(v));
                SensorValue pick = rank == null ? q.FirstOrDefault() : q.OrderByDescending(rank).FirstOrDefault();
                return pick != null ? pick.Copy() : null;
            }
        }

        private static bool Has(string s, string part) { return s != null && s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }
        private static bool IsCpu(SensorValue v) { return v.HwType == "Cpu"; }
        private static bool IsGpu(SensorValue v) { return v.HwType != null && v.HwType.StartsWith("Gpu", StringComparison.Ordinal); }

        /// <summary>
        /// Configured thresholds that LibreHardwareMonitor lists as temperature sensors (DDR5 SPD "Thermal Sensor
        /// Critical High Limit" = 85 °C, NVMe "Warning / Critical Temperature", "Temperature Sensor Resolution"…):
        /// constant values, never a reading. Shown in the table, but never picked as a part's temperature.
        /// </summary>
        internal static bool IsLimit(SensorValue v)
        {
            string n = v.Name;
            return Has(n, "Limit") || Has(n, "Threshold") || Has(n, "Resolution") || Has(n, "Warning") || Has(n, "Critical");
        }

        /// <summary>A real temperature reading (not a threshold, not a distance-to-TjMax).</summary>
        private static bool IsReading(SensorValue v) { return v.Kind == SensorKind.Temperature && v.Value > 0 && !IsLimit(v) && !Has(v.Name, "Distance"); }

        /// <summary>Tctl/Tdie on AMD, CPU Package on Intel, otherwise the hottest CPU sensor (null without the driver).</summary>
        public SensorValue CpuTemp
        {
            get
            {
                return Best(v => IsCpu(v) && v.Kind == SensorKind.Temperature && v.Value > 0 && (Has(v.Name, "Tctl") || Has(v.Name, "Tdie")))
                    ?? Best(v => IsCpu(v) && v.Kind == SensorKind.Temperature && v.Value > 0 && Has(v.Name, "Package"))
                    ?? Best(v => IsCpu(v) && IsReading(v), v => v.Value);
            }
        }

        public SensorValue CpuPower { get { return Best(v => IsCpu(v) && v.Kind == SensorKind.Power && Has(v.Name, "Package")); } }

        public SensorValue CpuVcore
        {
            get
            {
                return Best(v => IsCpu(v) && v.Kind == SensorKind.Voltage && v.Value > 0.3 && (v.Name == "Core (SVI2 TFN)" || v.Name == "Core (SVI3 TFN)" || v.Name == "CPU Core"))
                    ?? Best(v => v.Kind == SensorKind.Voltage && v.HwType == "SuperIO" && v.Value > 0.3 && v.Value < 2 && (Has(v.Name, "Vcore") || v.Name == "CPU Core"));
            }
        }

        public SensorValue GpuTemp { get { return Best(v => IsGpu(v) && v.Kind == SensorKind.Temperature && v.Name == "GPU Core"); } }
        public SensorValue GpuHotSpot { get { return Best(v => IsGpu(v) && v.Kind == SensorKind.Temperature && Has(v.Name, "Hot Spot")); } }
        public SensorValue GpuMemTemp { get { return Best(v => IsGpu(v) && v.Kind == SensorKind.Temperature && Has(v.Name, "Memory")); } }

        public SensorValue GpuPower
        {
            get
            {
                return Best(v => IsGpu(v) && v.Kind == SensorKind.Power && (v.Name == "GPU Package" || v.Name == "GPU Power"))
                    ?? Best(v => IsGpu(v) && v.Kind == SensorKind.Power, v => v.Value);
            }
        }

        /// <summary>Total CPU load (no driver needed).</summary>
        public SensorValue CpuLoad { get { return Best(v => IsCpu(v) && v.Kind == SensorKind.Load && v.Name == "CPU Total"); } }

        /// <summary>GPU core load (no driver needed).</summary>
        public SensorValue GpuLoad { get { return Best(v => IsGpu(v) && v.Kind == SensorKind.Load && v.Name == "GPU Core"); } }

        /// <summary>The 12 V rail as the motherboard Super I/O reports it (often only approximate).</summary>
        public SensorValue Rail12V
        {
            get { return Best(v => v.Kind == SensorKind.Voltage && (v.Name == "+12V" || v.Name == "12V" || v.Name == "+12 V") && v.Value > 8 && v.Value < 16); }
        }

        public SensorValue HottestDrive { get { return Best(v => v.HwType == "Storage" && IsReading(v), v => v.Value); } }
        public SensorValue HottestDimm { get { return Best(v => v.HwType == "Memory" && IsReading(v), v => v.Value); } }

        /// <summary>Key readings for the "last known status before the crash" (CPU, GPU, rails, drives, DIMMs).</summary>
        public List<string> KeyLines()
        {
            var lines = new List<string>();
            Action<string, SensorValue> add = (label, v) => { if (v != null) lines.Add(label + " " + v.Format(v.Value)); };
            add("CPU", CpuTemp);
            add("CPU", CpuPower);
            add("Vcore", CpuVcore);
            add("GPU", GpuTemp);
            add("GPU hot spot", GpuHotSpot);
            add("GPU memory", GpuMemTemp);
            add("GPU", GpuPower);
            add("+12V", Rail12V);
            add("DIMM", HottestDimm);
            add("SSD", HottestDrive);
            return lines;
        }

        // ==================== Elevated helper ====================
        public const string PipePrefix = "DumpFinder.Sensors.";

        private void StartHelper()
        {
            if (_pipe != null) return;
            string name = PipePrefix + Guid.NewGuid().ToString("N");
            NamedPipeServerStream pipe;
            try { pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous); }
            catch (Exception ex) { Log.Warn(ex); _full = FullSensorState.Unavailable; return; }
            _full = FullSensorState.Starting;
            _pipe = pipe;
            new Thread(() =>
            {
                // UAC prompt off the lock (it can stay up for a while).
                if (!Elevation.Launch(Elevation.ExePath, "--sensor-pipe " + name + " " + System.Diagnostics.Process.GetCurrentProcess().Id))
                {
                    lock (_lock) if (_pipe == pipe) { _full = FullSensorState.Declined; _pipe = null; }
                    try { pipe.Dispose(); } catch { }
                    return;
                }
                ReadHelper(pipe);
            }) { IsBackground = true, Name = "df-sensor-helper" }.Start();
        }

        private void StopHelper()
        {
            NamedPipeServerStream p = _pipe;
            _pipe = null;
            _helperLive = false;
            if (p != null) { try { p.Dispose(); } catch { } } // the helper sees a broken pipe and exits
            if (_full == FullSensorState.Starting || (_full == FullSensorState.Live && !Elevation.IsAdministrator())) _full = FullSensorState.None;
            lock (_lock)
            {
                var helperIds = _order.Where(id => _values[id].FromHelper).ToList();
                foreach (string id in helperIds) { _values.Remove(id); _order.Remove(id); }
            }
        }

        private void ReadHelper(NamedPipeServerStream pipe)
        {
            try
            {
                IAsyncResult ar = pipe.BeginWaitForConnection(null, null);
                if (!ar.AsyncWaitHandle.WaitOne(30000)) { MarkHelperDown(pipe); return; }
                pipe.EndWaitForConnection(ar);
                using (var sr = new StreamReader(pipe, Encoding.UTF8))
                {
                    var batch = new List<RawReading>();
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (_pipe != pipe) return;
                        if (line == "ERR") break;
                        if (line == "E")
                        {
                            // Drop the in-process copies of what the helper now reports (same identifiers anyway).
                            _helperLive = true;
                            _full = FullSensorState.Live;
                            Commit(batch, true);
                            batch = new List<RawReading>();
                            continue;
                        }
                        string[] f = line.Split('\t');
                        double val;
                        if (f.Length != 7 || f[0] != "S" || !double.TryParse(f[6], NumberStyles.Float, CultureInfo.InvariantCulture, out val)) continue;
                        batch.Add(new RawReading { Id = f[1], HwType = f[2], Hardware = f[3], Type = f[4], Name = f[5], Value = val });
                    }
                }
                MarkHelperDown(pipe);
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { if (_pipe == pipe) { Log.Warn(ex); MarkHelperDown(pipe); } }
        }

        private void MarkHelperDown(NamedPipeServerStream pipe)
        {
            lock (_lock)
            {
                if (_pipe != pipe) return;
                _pipe = null;
                _helperLive = false;
                _full = FullSensorState.Unavailable;
            }
            try { pipe.Dispose(); } catch { }
        }

        private static string Clean(string s) { return s == null ? "" : Regex.Replace(s, @"[\t\r\n]", " "); }

        /// <summary>
        /// --sensor-pipe &lt;name&gt; &lt;parent pid&gt;: runs elevated, reads every sensor once per second and writes it into
        /// the parent's pipe until the parent exits or closes the pipe. Only connects to a pipe name this app generates.
        /// </summary>
        public static int ServePipe(string pipeName, string parentPid)
        {
            int pid;
            if (pipeName == null || !Regex.IsMatch(pipeName, "^" + Regex.Escape(PipePrefix) + "[0-9a-f]{32}$") || !int.TryParse(parentPid, out pid))
                return 2;
            Computer c = null;
            try
            {
                System.Diagnostics.Process parent = System.Diagnostics.Process.GetProcessById(pid);
                using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                {
                    client.Connect(15000);
                    using (var w = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = false })
                    {
                        try
                        {
                            c = new Computer
                            {
                                IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsMotherboardEnabled = true,
                                IsControllerEnabled = true, IsStorageEnabled = true, IsPsuEnabled = true, IsBatteryEnabled = true
                            };
                            c.Open();
                        }
                        catch (Exception ex) { Log.Warn(ex); w.WriteLine("ERR"); w.Flush(); return 1; }
                        var until = DateTime.Now.AddHours(26); // never outlives the longest schedule by much
                        while (!parent.HasExited && DateTime.Now < until)
                        {
                            var batch = new List<RawReading>();
                            foreach (IHardware hw in c.Hardware.ToList()) Collect(hw, batch);
                            foreach (RawReading r in batch)
                                w.WriteLine("S\t" + Clean(r.Id) + "\t" + Clean(r.HwType) + "\t" + Clean(r.Hardware) + "\t" + Clean(r.Type) + "\t" + Clean(r.Name) + "\t"
                                            + r.Value.ToString("R", CultureInfo.InvariantCulture));
                            w.WriteLine("E");
                            w.Flush();
                            Thread.Sleep(1000);
                        }
                    }
                }
            }
            catch (IOException) { } // pipe closed by the app: normal end
            catch (Exception ex) { Log.Warn(ex); return 1; }
            finally { if (c != null) { try { c.Close(); } catch { } } }
            return 0;
        }
    }

    /// <summary>Writes every sensor once per second to a CSV file (one column per sensor, fixed at the first tick).</summary>
    public sealed class SensorCsv : IDisposable
    {
        private readonly StreamWriter _w;
        private List<string> _ids;
        private readonly object _lock = new object();
        public string Path { get; private set; }

        private SensorCsv(string path, StreamWriter w) { Path = path; _w = w; }

        public static string Folder { get { return System.IO.Path.Combine(Localizer.AppDataDir, "sensorlogs"); } }

        public static SensorCsv Start()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                // Keep the 20 most recent logs.
                foreach (string old in new DirectoryInfo(Folder).GetFiles("sensors_*.csv").OrderByDescending(f => f.CreationTimeUtc).Skip(19).Select(f => f.FullName))
                {
                    try { File.Delete(old); } catch { }
                }
                string path = System.IO.Path.Combine(Folder, "sensors_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv");
                return new SensorCsv(path, new StreamWriter(path, false, new UTF8Encoding(true)));
            }
            catch (Exception ex) { Log.Warn(ex); return null; }
        }

        private static string Q(string s) { return "\"" + (s ?? "").Replace("\"", "\"\"") + "\""; }

        public void Write(List<SensorValue> snap, string stage)
        {
            lock (_lock)
            {
                try
                {
                    if (_ids == null)
                    {
                        if (snap.Count == 0) return;
                        _ids = snap.Select(s => s.Id).ToList();
                        var head = new StringBuilder("\"Time\",\"Stage\"");
                        // LibreHardwareMonitor can give several sensors the same name (D3D engines of a GPU…): every column
                        // name must still be unique, or spreadsheet and script readers reject the file.
                        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (SensorValue s in snap)
                        {
                            string name = s.Hardware + " / " + s.Name + " [" + UnitOf(s) + "]";
                            for (int n = 2; !used.Add(name); n++) name = s.Hardware + " / " + s.Name + " #" + n + " [" + UnitOf(s) + "]";
                            head.Append(',').Append(Q(name));
                        }
                        _w.WriteLine(head.ToString());
                    }
                    var byId = snap.ToDictionary(s => s.Id, s => s);
                    var row = new StringBuilder(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',').Append(Q(stage));
                    foreach (string id in _ids)
                    {
                        SensorValue v;
                        row.Append(',');
                        if (byId.TryGetValue(id, out v) && !double.IsNaN(v.Value))
                            row.Append(v.Value.ToString(v.Kind == SensorKind.Voltage ? "0.0000" : "0.###", CultureInfo.InvariantCulture));
                    }
                    _w.WriteLine(row.ToString());
                    _w.Flush();
                }
                catch (Exception ex) { Log.Warn(ex); }
            }
        }

        private static string UnitOf(SensorValue s)
        {
            switch (s.Kind)
            {
                case SensorKind.Temperature: return "°C";
                case SensorKind.Voltage: return "V";
                case SensorKind.Power: return "W";
                case SensorKind.Current: return "A";
                case SensorKind.Fan: return "RPM";
                case SensorKind.Clock: return "MHz";
                case SensorKind.Load: return "%";
                case SensorKind.Throughput: return "B/s";
                default: return s.Unit ?? "";
            }
        }

        public void Dispose()
        {
            lock (_lock) { try { _w.Dispose(); } catch { } }
        }
    }
}
