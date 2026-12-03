using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WinCrashDoctor.Stress
{
    /// <summary>
    /// --stress-selftest &lt;out.txt&gt; [cpu,ram,disk,gpu]: short runs of every engine, each twice — clean (must pass)
    /// and with one injected fault on the real code path (must fail). Nothing is written to the history.
    /// </summary>
    internal static class StressSelfTest
    {
        public static int Run(string outPath, string only)
        {
            Localizer.ReadOnlySettings = true; // no history, no marker
            Localizer.Current = AppLang.FR;
            var parts = new HashSet<string>((only ?? "cpu,ram,disk,gpu,linpack,cpuopts,ramopts,monitor,sensors").Split(','), StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            sb.AppendLine("Dump Finder stress self-test " + DateTime.Now.ToString("s"));
            sb.AppendLine("SIMD: " + CpuWork.SimdLabel + " · Vector<double>.Count=" + System.Numerics.Vector<double>.Count + " · cores=" + StressPlanner.PhysicalCores + " · threads=" + Environment.ProcessorCount + " · 64-bit=" + Environment.Is64BitProcess);
            int failures = 0;

            Action<string, StressStage, Action, StressOutcome, bool> checkT = null;
            Action<string, StressStage, Action, StressOutcome> check = (label, stage, arm, expected) => checkT(label, stage, arm, expected, false);
            checkT = (label, stage, arm, expected, cpuTemp) =>
            {
                // Written before each check: if the process dies (CI), the report still names the check that was running.
                try { System.IO.File.WriteAllText(outPath, sb + Environment.NewLine + "EN COURS : " + label + Environment.NewLine, new UTF8Encoding(false)); } catch { }
                if (arm != null) arm();
                var samples = new List<StressSample>();
                var runner = new StressRunner();
                var rec = runner.RunAsync(new StressPlan { Kind = StressPlanKind.Quick, Stages = new List<StressStage> { stage } }, s => { lock (samples) samples.Add(s); }, cpuTemp, new StressSettings { RecordCsv = false, Sound = false })
                                .GetAwaiter().GetResult();
                StressStageResult r = rec.Stages[0];
                bool ok = r.Outcome == expected;
                if (!ok) failures++;
                sb.AppendLine();
                sb.AppendLine((ok ? "[OK]   " : "[FAIL] ") + label + " → " + r.Outcome + " (attendu " + expected + ") en " + r.DurationSec + " s");
                sb.AppendLine("       " + Localizer.Render(r.Summary));
                StressSample last;
                lock (samples) last = samples.LastOrDefault(x => x.Tiles != null);
                if (last != null)
                    sb.AppendLine("       dernier relevé : " + last.Status + " | " + string.Join(" | ", last.Tiles.Select(t => t.Title + " = " + t.Value + " (" + t.Sub + ")")));
                lock (samples)
                    foreach (var l in samples.Where(x => x.LogLine != null)) sb.AppendLine("       log : " + l.LogLine);
                StressFaults.Cpu = StressFaults.Gpu = StressFaults.Ram = StressFaults.Disk = StressFaults.Vram = 0;
                StressFaults.HotCpuC = 0;
            };

            if (parts.Contains("cpu"))
            {
                check("CPU tous cœurs", new StressStage { Kind = StressStageKind.CpuAllCore, DurationSec = 8 }, null, StressOutcome.Passed);
                check("CPU tous cœurs + faute injectée", new StressStage { Kind = StressStageKind.CpuAllCore, DurationSec = 8 }, () => StressFaults.Cpu = 1, StressOutcome.Failed);
                check("CPU cœur par cœur (3 s/cœur)", new StressStage { Kind = StressStageKind.CpuPerCore, PerCoreSec = 3, DurationSec = 3 * StressPlanner.PhysicalCores }, null, StressOutcome.Passed);
                // Thermal cutoff: a simulated 101 °C held for 15 s must stop the stage (Warning) well before its 40 s.
                var hotWatch = System.Diagnostics.Stopwatch.StartNew();
                check("CPU + surchauffe simulée (101 °C)", new StressStage { Kind = StressStageKind.CpuAllCore, DurationSec = 40 }, () => StressFaults.HotCpuC = 101, StressOutcome.Warning);
                sb.AppendLine((hotWatch.Elapsed.TotalSeconds < 30 ? "[OK]   " : "[FAIL] ") + "coupure thermique avant la fin de l'étape (" + (int)hotWatch.Elapsed.TotalSeconds + " s)");
                if (hotWatch.Elapsed.TotalSeconds >= 30) failures++;
            }
            if (parts.Contains("cpuopts"))
            {
                check("CPU grand jeu de données + Extrême + charge variable", new StressStage { Kind = StressStageKind.CpuAllCore, DurationSec = 8, Opt = new StressOptions { CpuDataSet = CpuDataSet.Large, CpuMode = CpuMode.Extreme, CpuLoad = CpuLoadType.Variable } }, null, StressOutcome.Passed);
                check("CPU moyen + threads fixes + faute (compte les erreurs)", new StressStage { Kind = StressStageKind.CpuAllCore, DurationSec = 6, Opt = new StressOptions { CpuDataSet = CpuDataSet.Medium, CpuThreadMode = CpuThreadMode.Fixed, CpuThreads = 3 } }, () => StressFaults.Cpu = 1, StressOutcome.Failed);
                check("CPU cœur par cœur, 2 threads/cœur, SIMD (2 s/cœur)", new StressStage { Kind = StressStageKind.CpuPerCore, PerCoreSec = 2, DurationSec = 2 * StressPlanner.PhysicalCores, Opt = new StressOptions { ThreadsPerCore = 2, CoreInstr = CpuInstr.Simd } }, null, StressOutcome.Passed);
                check("CPU cœur par cœur + faute", new StressStage { Kind = StressStageKind.CpuPerCore, PerCoreSec = 2, DurationSec = 2 * StressPlanner.PhysicalCores }, () => StressFaults.Cpu = 1, StressOutcome.Failed);
            }
            if (parts.Contains("linpack"))
            {
                LinpackStress.MaxN = 512;
                check("Linpack (512 × 512)", new StressStage { Kind = StressStageKind.Linpack, DurationSec = 8 }, null, StressOutcome.Passed);
                check("Linpack + valeur corrompue (Freivalds)", new StressStage { Kind = StressStageKind.Linpack, DurationSec = 8 }, () => StressFaults.Cpu = 1, StressOutcome.Failed);
                LinpackStress.MaxN = 16384;
            }
            if (parts.Contains("ramopts"))
            {
                RamStress.MaxTestBytes = 1L << 30;
                foreach (RamPreset p in new[] { RamPreset.Extreme, RamPreset.Walking, RamPreset.Spike, RamPreset.Heat })
                {
                    check("RAM préréglage " + p, new StressStage { Kind = StressStageKind.Ram, DurationSec = 8, Opt = new StressOptions { RamPreset = p } }, null, StressOutcome.Passed);
                    check("RAM préréglage " + p + " + bit inversé", new StressStage { Kind = StressStageKind.Ram, DurationSec = 8, Opt = new StressOptions { RamPreset = p } }, () => StressFaults.Ram = 1, StressOutcome.Failed);
                }
                check("RAM bit fade (10 s de repos)", new StressStage { Kind = StressStageKind.Ram, DurationSec = 16, Opt = new StressOptions { RamPreset = RamPreset.BitFade, BitFadeMinutes = 1 } }, null, StressOutcome.Passed);
                check("RAM bit fade + bit perdu", new StressStage { Kind = StressStageKind.Ram, DurationSec = 16, Opt = new StressOptions { RamPreset = RamPreset.BitFade, BitFadeMinutes = 1 } }, () => StressFaults.Ram = 1, StressOutcome.Failed);
                check("CPU + RAM ensemble", new StressStage { Kind = StressStageKind.CpuRam, DurationSec = 8 }, null, StressOutcome.Passed);
                check("CPU + RAM + faute CPU", new StressStage { Kind = StressStageKind.CpuRam, DurationSec = 8 }, () => StressFaults.Cpu = 1, StressOutcome.Failed);
            }
            if (parts.Contains("monitor"))
                check("Surveillance seule", new StressStage { Kind = StressStageKind.Monitor, DurationSec = 5 }, null, StressOutcome.Passed);
            if (parts.Contains("cputemp"))
                checkT("CPU tous cœurs + température (autorisation Windows)", new StressStage { Kind = StressStageKind.CpuAllCore, DurationSec = 12 }, null, StressOutcome.Passed, true);
            if (parts.Contains("ram"))
            {
                RamStress.MaxTestBytes = 1L << 30;
                check("RAM (1 Go)", new StressStage { Kind = StressStageKind.Ram, DurationSec = 10 }, null, StressOutcome.Passed);
                check("RAM (1 Go) + bit inversé", new StressStage { Kind = StressStageKind.Ram, DurationSec = 10 }, () => StressFaults.Ram = 1, StressOutcome.Failed);
            }
            if (parts.Contains("disk"))
            {
                check("SSD (1 Go)", new StressStage { Kind = StressStageKind.Disk, DurationSec = 12, DiskSpanBytes = 1L << 30 }, null, StressOutcome.Passed);
                check("SSD (1 Go) + octet corrompu", new StressStage { Kind = StressStageKind.Disk, DurationSec = 12, DiskSpanBytes = 1L << 30 }, () => StressFaults.Disk = 1, StressOutcome.Failed);
            }
            if (parts.Contains("gpu"))
            {
                check("GPU calcul vérifié", new StressStage { Kind = StressStageKind.GpuCompute, DurationSec = 6 }, null, StressOutcome.Passed);
                check("GPU calcul + valeur corrompue", new StressStage { Kind = StressStageKind.GpuCompute, DurationSec = 6 }, () => StressFaults.Gpu = 1, StressOutcome.Failed);
                check("VRAM", new StressStage { Kind = StressStageKind.Vram, DurationSec = 8 }, null, StressOutcome.Passed);
                check("VRAM + erreur injectée", new StressStage { Kind = StressStageKind.Vram, DurationSec = 8 }, () => StressFaults.Vram = 1, StressOutcome.Failed);
                check("Pics CPU + GPU", new StressStage { Kind = StressStageKind.Transient, DurationSec = 8 }, null, StressOutcome.Passed);
                check("GPU charge alternée 100 % ↔ 20 % / 300 ms", new StressStage { Kind = StressStageKind.GpuCompute, DurationSec = 6, Opt = new StressOptions { GpuMode = GpuLoadMode.Switch, GpuIntensity1 = 100, GpuIntensity2 = 20, GpuSwitchMs = 300 } }, null, StressOutcome.Passed);
                check("GPU charge variable + valeur corrompue", new StressStage { Kind = StressStageKind.GpuCompute, DurationSec = 6, Opt = new StressOptions { GpuMode = GpuLoadMode.Variable, GpuIntensity1 = 20, GpuIntensity2 = 100, GpuStepSec = 2 } }, () => StressFaults.Gpu = 1, StressOutcome.Failed);
                check("Puissance CPU + GPU", new StressStage { Kind = StressStageKind.Power, DurationSec = 8 }, null, StressOutcome.Passed);
            }

            if (parts.Contains("sensors"))
            {
                // Threshold "sensors" seen on a real DDR5 + NVMe machine: never picked as a temperature.
                string[] limits = { "Thermal Sensor Critical High Limit", "Thermal Sensor High Limit", "Thermal Sensor Low Limit",
                                    "Temperature Sensor Resolution", "Warning Temperature", "Critical Temperature" };
                string[] readings = { "DIMM #0", "Composite Temperature", "Temperature #1", "Core (Tctl/Tdie)", "GPU Memory Junction" };
                bool okLimits = limits.All(n => SensorHub.IsLimit(new SensorValue { Name = n, Kind = SensorKind.Temperature }))
                             && readings.All(n => !SensorHub.IsLimit(new SensorValue { Name = n, Kind = SensorKind.Temperature }));
                if (!okLimits) failures++;
                sb.AppendLine();
                sb.AppendLine((okLimits ? "[OK]   " : "[FAIL] ") + "Seuils (Limit, Warning, Critical, Resolution) exclus, vraies températures gardées");

                // Duplicate sensor names (GPU D3D engines): the CSV header must still have unique column names.
                bool okCsv = false;
                SensorCsv csv = SensorCsv.Start();
                if (csv != null)
                {
                    var snap = new List<SensorValue>
                    {
                        new SensorValue { Id = "/gpu/0/load/1", Hardware = "GPU", Name = "D3D Video Decode", Kind = SensorKind.Load, Value = 1 },
                        new SensorValue { Id = "/gpu/0/load/2", Hardware = "GPU", Name = "D3D Video Decode", Kind = SensorKind.Load, Value = 2 },
                        new SensorValue { Id = "/gpu/0/load/3", Hardware = "GPU", Name = "D3D Video Decode", Kind = SensorKind.Load, Value = 3 }
                    };
                    csv.Write(snap, "test");
                    csv.Dispose();
                    string header = System.IO.File.ReadAllLines(csv.Path)[0];
                    var cols = header.Split(new[] { "\",\"" }, StringSplitOptions.None);
                    okCsv = cols.Length == 5 && cols.Distinct().Count() == cols.Length;
                    try { System.IO.File.Delete(csv.Path); } catch { }
                    sb.AppendLine("       en-tête : " + header);
                }
                if (!okCsv) failures++;
                sb.AppendLine((okCsv ? "[OK]   " : "[FAIL] ") + "CSV : noms de colonnes uniques malgré des capteurs homonymes");
            }
            if (parts.Contains("bench"))
            {
                var bp = new Bench.Progress();
                foreach (BenchKind k in new[] { BenchKind.CpuSingle, BenchKind.CpuMulti, BenchKind.Memory, BenchKind.Latency, BenchKind.Storage })
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    List<BenchResult> res = Bench.Run(k, bp, null);
                    bool ok = res.Count > 0 && res.All(r => r.Value > 0 && !double.IsNaN(r.Value) && !double.IsInfinity(r.Value));
                    if (!ok) failures++;
                    sb.AppendLine();
                    sb.AppendLine((ok ? "[OK]   " : "[FAIL] ") + "Benchmark " + k + " en " + (int)sw.Elapsed.TotalSeconds + " s");
                    foreach (BenchResult r in res) sb.AppendLine("       " + r.Id + " = " + r.Value.ToString("0.##") + " " + r.Unit);
                }
            }

            sb.AppendLine();
            sb.AppendLine(failures == 0 ? "TOUT EST CONFORME" : failures + " ÉCART(S)");
            System.IO.File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            return failures;
        }
    }
}
