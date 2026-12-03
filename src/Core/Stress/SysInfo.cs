using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace WinCrashDoctor.Stress
{
    public sealed class SysInfoSection
    {
        public string Title;
        public List<KeyValuePair<string, string>> Rows = new List<KeyValuePair<string, string>>();
        public void Add(string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) Rows.Add(new KeyValuePair<string, string>(label, value.Trim()));
        }
    }

    /// <summary>
    /// System information for the stability test page and its report: CPU (topology, caches, instruction sets,
    /// microcode), memory modules, motherboard / BIOS / Secure Boot, graphics cards (with their real video memory),
    /// drives and Windows. Read-only, no driver needed, every probe is best effort.
    /// </summary>
    public static class SysInfo
    {
        [DllImport("kernel32.dll")]
        private static extern bool IsProcessorFeaturePresent(int feature);

        public static List<SysInfoSection> Collect()
        {
            var list = new List<SysInfoSection>();
            Try(() => list.Add(Cpu()));
            Try(() => list.Add(Memory()));
            Try(() => list.Add(Board()));
            Try(() => list.Add(Gpu()));
            Try(() => list.Add(Drives()));
            Try(() => list.Add(Os()));
            return list.Where(s => s != null && s.Rows.Count > 0).ToList();
        }

        /// <summary>Plain text (Copy button, report).</summary>
        public static string ToText(List<SysInfoSection> sections)
        {
            var sb = new StringBuilder();
            foreach (SysInfoSection s in sections)
            {
                sb.AppendLine("== " + s.Title);
                foreach (var r in s.Rows) sb.AppendLine(r.Key + ": " + r.Value);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static void Try(Action a) { try { a(); } catch (Exception ex) { Log.Warn(ex); } }

        private static IEnumerable<ManagementObject> Query(string wql, string scope = null)
        {
            var result = new List<ManagementObject>();
            try
            {
                using (var s = scope == null ? new ManagementObjectSearcher(wql) : new ManagementObjectSearcher(scope, wql))
                    foreach (ManagementObject mo in s.Get()) result.Add(mo);
            }
            catch (Exception ex) { Log.Warn(ex); }
            return result;
        }

        private static string Str(ManagementObject mo, string prop)
        {
            try { object v = mo[prop]; return v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture).Trim(); }
            catch { return null; }
        }

        private static long Num(ManagementObject mo, string prop)
        {
            try { object v = mo[prop]; return v == null ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private static string L(string key) { return Localizer.S(key); }

        // ==================== CPU ====================
        private static SysInfoSection Cpu()
        {
            var s = new SysInfoSection { Title = L("sysinfo.cpu") };
            ManagementObject p = Query("SELECT Name, Manufacturer, Description, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, SocketDesignation, VirtualizationFirmwareEnabled FROM Win32_Processor").FirstOrDefault();
            if (p != null)
            {
                s.Add(L("sysinfo.name"), Str(p, "Name"));
                s.Add(L("sysinfo.manufacturer"), Str(p, "Manufacturer"));
                string desc = Str(p, "Description"); // "AMD64 Family 25 Model 97 Stepping 2"
                if (desc != null)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(desc, @"Family (\d+) Model (\d+) Stepping (\d+)");
                    if (m.Success)
                        s.Add(L("sysinfo.family_model_stepping"), string.Format(CultureInfo.InvariantCulture, "{0:X}h / {1:X}h / {2}",
                            int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Value));
                }
                s.Add(L("sysinfo.socket"), Str(p, "SocketDesignation"));
                long mhz = Num(p, "MaxClockSpeed");
                if (mhz > 0) s.Add(L("sysinfo.base_clock"), mhz.ToString("N0", Localizer.Culture) + " MHz");
                object virt = null;
                try { virt = p["VirtualizationFirmwareEnabled"]; } catch { }
                if (virt is bool) s.Add(L("sysinfo.virtualization"), (bool)virt ? L("sysinfo.enabled") : L("sysinfo.disabled"));
            }
            s.Add(L("sysinfo.cores_threads"), StressPlanner.PhysicalCores + " / " + Environment.ProcessorCount
                                     + (Topology.Hybrid ? " (" + Topology.HybridLabel + ")" : ""));
            s.Add(L("sysinfo.caches"), "L1d " + StressText.SmallSize(Topology.L1) + " · L2 " + StressText.SmallSize(Topology.L2)
                               + (Topology.HasL3 ? " · L3 " + StressText.Size(Topology.L3) : ""));
            var isa = new List<string>();
            if (IsProcessorFeaturePresent(37)) isa.Add("SSE4.1");
            if (IsProcessorFeaturePresent(38)) isa.Add("SSE4.2");
            if (IsProcessorFeaturePresent(39)) isa.Add("AVX");
            if (IsProcessorFeaturePresent(40)) isa.Add("AVX2");
            if (IsProcessorFeaturePresent(41)) isa.Add("AVX-512");
            s.Add(L("sysinfo.instructions"), string.Join(", ", isa) + " · " + L("sysinfo.used_by_tests") + " " + CpuWork.SimdLabel);
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    byte[] rev = k != null ? k.GetValue("Update Revision") as byte[] : null;
                    if (rev != null && rev.Length >= 8)
                    {
                        uint v = BitConverter.ToUInt32(rev, 4);
                        if (v == 0) v = BitConverter.ToUInt32(rev, 0);
                        if (v != 0) s.Add(L("sysinfo.microcode"), "0x" + v.ToString("X", CultureInfo.InvariantCulture));
                    }
                }
            }
            catch (Exception ex) { Log.Warn(ex); }
            return s;
        }

        // ==================== Memory ====================
        private static string MemType(long smbios)
        {
            switch (smbios)
            {
                case 20: return "DDR";
                case 21: return "DDR2";
                case 24: return "DDR3";
                case 26: return "DDR4";
                case 27: return "LPDDR";
                case 28: return "LPDDR2";
                case 29: return "LPDDR3";
                case 30: return "LPDDR4";
                case 34: return "DDR5";
                case 35: return "LPDDR5";
                default: return null;
            }
        }

        private static SysInfoSection Memory()
        {
            var s = new SysInfoSection { Title = L("sysinfo.memory") };
            s.Add(L("sysinfo.installed"), StressText.Gb(Native.TotalPhys()) + " · " + L("sysinfo.free") + " " + StressText.Gb(Native.AvailablePhys()));
            List<ManagementObject> mods = Query("SELECT BankLabel, DeviceLocator, Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, ConfiguredVoltage FROM Win32_PhysicalMemory").ToList();
            long slots = Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray").Sum(m => Num(m, "MemoryDevices"));
            if (mods.Count > 0) s.Add(L("sysinfo.slots"), mods.Count + (slots > 0 ? " / " + slots : ""));
            foreach (ManagementObject m in mods)
            {
                string loc = Str(m, "DeviceLocator");
                string bank = Str(m, "BankLabel");
                string where = string.IsNullOrEmpty(loc) ? bank : (string.IsNullOrEmpty(bank) || loc.Contains(bank) ? loc : bank + " / " + loc);
                var parts = new List<string>();
                string make = Str(m, "Manufacturer");
                string pn = Str(m, "PartNumber");
                string id = ((make == null || make.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || make == "0000" ? "" : make + " ") + (pn ?? "")).Trim();
                if (id.Length > 0) parts.Add(id);
                long cap = Num(m, "Capacity");
                if (cap > 0) parts.Add(StressText.Gb(cap));
                string t = MemType(Num(m, "SMBIOSMemoryType"));
                if (t != null) parts.Add(t);
                long rated = Num(m, "Speed"), conf = Num(m, "ConfiguredClockSpeed");
                if (conf > 0) parts.Add(conf + " MT/s" + (rated > 0 && rated != conf ? " (" + L("sysinfo.rated") + " " + rated + ")" : ""));
                long mv = Num(m, "ConfiguredVoltage");
                if (mv > 0) parts.Add((mv / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " V");
                s.Add(string.IsNullOrEmpty(where) ? L("sysinfo.module") : where, string.Join(" · ", parts));
            }
            return s;
        }

        // ==================== Motherboard & BIOS ====================
        private static SysInfoSection Board()
        {
            var s = new SysInfoSection { Title = L("sysinfo.board") };
            ManagementObject b = Query("SELECT Manufacturer, Product, Version FROM Win32_BaseBoard").FirstOrDefault();
            if (b != null)
            {
                string ver = Str(b, "Version");
                s.Add(L("sysinfo.motherboard"), (Str(b, "Manufacturer") + " " + Str(b, "Product")).Trim()
                                        + (string.IsNullOrEmpty(ver) || ver.IndexOf("filled", StringComparison.OrdinalIgnoreCase) >= 0 || ver.IndexOf("default", StringComparison.OrdinalIgnoreCase) >= 0 ? "" : " (" + ver + ")"));
            }
            ManagementObject bios = Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS").FirstOrDefault();
            if (bios != null)
            {
                s.Add(L("sysinfo.bios"), (Str(bios, "Manufacturer") + " " + Str(bios, "SMBIOSBIOSVersion")).Trim());
                string d = Str(bios, "ReleaseDate");
                if (d != null && d.Length >= 8)
                {
                    DateTime dt;
                    if (DateTime.TryParseExact(d.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                        s.Add(L("sysinfo.bios_date"), dt.ToString("d", Localizer.Culture));
                }
            }
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                {
                    object v = k != null ? k.GetValue("UEFISecureBootEnabled") : null;
                    if (v != null) s.Add(L("sysinfo.secure_boot"), Convert.ToInt32(v) == 1 ? L("sysinfo.enabled") : L("sysinfo.disabled"));
                }
            }
            catch (Exception ex) { Log.Warn(ex); }
            return s;
        }

        // ==================== Graphics ====================
        private static SysInfoSection Gpu()
        {
            var s = new SysInfoSection { Title = L("sysinfo.gpu") };
            var vram = VramFromRegistry();
            foreach (ManagementObject g in Query("SELECT Name, DriverVersion, DriverDate, AdapterRAM, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController"))
            {
                string name = Str(g, "Name");
                if (string.IsNullOrEmpty(name)) continue;
                var parts = new List<string>();
                long mem;
                if (!vram.TryGetValue(name, out mem)) mem = Num(g, "AdapterRAM");
                if (mem > 0) parts.Add(StressText.Gb(mem) + " VRAM");
                string drv = Str(g, "DriverVersion");
                if (drv != null) parts.Add(L("sysinfo.driver") + " " + drv);
                string dd = Str(g, "DriverDate");
                DateTime dt;
                if (dd != null && dd.Length >= 8 && DateTime.TryParseExact(dd.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    parts.Add(dt.ToString("d", Localizer.Culture));
                long w = Num(g, "CurrentHorizontalResolution"), h = Num(g, "CurrentVerticalResolution"), hz = Num(g, "CurrentRefreshRate");
                if (w > 0 && h > 0) parts.Add(w + "×" + h + (hz > 1 ? " @ " + hz + " Hz" : ""));
                s.Add(name, string.Join(" · ", parts));
            }
            return s;
        }

        /// <summary>Win32_VideoController caps AdapterRAM at 4 GB; the driver's qwMemorySize is the real figure.</summary>
        private static Dictionary<string, long> VramFromRegistry()
        {
            var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls == null) return d;
                    foreach (string sub in cls.GetSubKeyNames())
                    {
                        if (sub.Length != 4) continue;
                        try
                        {
                            using (var k = cls.OpenSubKey(sub))
                            {
                                string desc = k != null ? k.GetValue("DriverDesc") as string : null;
                                object q = k != null ? k.GetValue("HardwareInformation.qwMemorySize") : null;
                                if (desc == null || q == null) continue;
                                long v = q is long ? (long)q : (q is byte[] && ((byte[])q).Length >= 8 ? BitConverter.ToInt64((byte[])q, 0) : 0);
                                if (v > 0) d[desc] = v;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex) { Log.Warn(ex); }
            return d;
        }

        // ==================== Drives ====================
        private static SysInfoSection Drives()
        {
            var s = new SysInfoSection { Title = L("sysinfo.drives") };
            foreach (ManagementObject d in Query("SELECT FriendlyName, MediaType, BusType, Size, FirmwareVersion, HealthStatus FROM MSFT_PhysicalDisk", @"\\.\root\Microsoft\Windows\Storage"))
            {
                var parts = new List<string>();
                long size = Num(d, "Size");
                if (size > 0) parts.Add(StressText.Gb(size));
                long media = Num(d, "MediaType"), bus = Num(d, "BusType");
                string busName = bus == 17 ? "NVMe" : bus == 11 ? "SATA" : bus == 7 ? "USB" : bus == 8 ? "RAID" : bus == 10 ? "SAS" : null;
                string mediaName = media == 4 ? "SSD" : media == 3 ? "HDD" : media == 5 ? "SCM" : null;
                string kind = ((busName ?? "") + " " + (mediaName ?? "")).Trim();
                if (kind.Length > 0) parts.Add(kind);
                string fw = Str(d, "FirmwareVersion");
                if (!string.IsNullOrEmpty(fw)) parts.Add(L("sysinfo.firmware") + " " + fw);
                long health = Num(d, "HealthStatus");
                parts.Add(health == 0 ? L("sysinfo.healthy") : health == 1 ? L("sysinfo.warning") : L("sysinfo.unhealthy"));
                s.Add(Str(d, "FriendlyName") ?? L("sysinfo.drive"), string.Join(" · ", parts));
            }
            return s;
        }

        // ==================== Windows ====================
        private static SysInfoSection Os()
        {
            var s = new SysInfoSection { Title = L("sysinfo.windows") };
            ManagementObject os = Query("SELECT Caption, Version, LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
            string build = null;
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        string disp = k.GetValue("DisplayVersion") as string;
                        object ubr = k.GetValue("UBR");
                        build = (k.GetValue("CurrentBuildNumber") as string) + (ubr != null ? "." + ubr : "") + (disp != null ? " (" + disp + ")" : "");
                    }
                }
            }
            catch (Exception ex) { Log.Warn(ex); }
            if (os != null)
            {
                s.Add(L("sysinfo.edition"), Str(os, "Caption"));
                s.Add(L("sysinfo.build"), build ?? Str(os, "Version"));
                string boot = Str(os, "LastBootUpTime");
                if (boot != null)
                {
                    try
                    {
                        DateTime t = ManagementDateTimeConverter.ToDateTime(boot);
                        TimeSpan up = DateTime.Now - t;
                        s.Add(L("sysinfo.uptime"), string.Format(CultureInfo.InvariantCulture, "{0} d {1:00} h {2:00}", (int)up.TotalDays, up.Hours, up.Minutes));
                    }
                    catch { }
                }
            }
            ManagementObject plan = Query("SELECT ElementName FROM Win32_PowerPlan WHERE IsActive = TRUE", @"\\.\root\cimv2\power").FirstOrDefault();
            if (plan != null) s.Add(L("sysinfo.power_plan"), Str(plan, "ElementName"));
            s.Add(L("sysinfo.admin"), Elevation.IsAdministrator() ? L("sysinfo.yes") : L("sysinfo.no"));
            s.Add("PawnIO", CpuTempReader.PawnIoInstalled ? L("sysinfo.installed_driver") : L("sysinfo.not_installed"));
            return s;
        }
    }
}
