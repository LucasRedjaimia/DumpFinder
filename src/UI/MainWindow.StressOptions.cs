using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WinCrashDoctor.Stress;

namespace WinCrashDoctor
{
    /// <summary>
    /// Stability test › options of the selected test (data set, mode, load shape, memory preset, drive…), the
    /// certificate level, the custom schedule editor, and the safety settings. Every change is saved at once.
    /// </summary>
    public partial class MainWindow
    {
        private StackPanel _stressOptPanel, _stressSafetyPanel;

        // ==================== Small controls ====================
        private TextBlock OptCaption(string text, double top = 8)
        {
            return ResFg(new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4), TextWrapping = TextWrapping.Wrap }, "TextSecondary");
        }

        private TextBlock OptHint(string text)
        {
            return ResFg(new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), LineHeight = 16 }, "TextMuted");
        }

        private ComboBox OptCombo(Panel host, string caption, string[] items, int selected, Action<int> set)
        {
            TextBlock cap = OptCaption(caption);
            host.Children.Add(cap);
            var cb = new ComboBox();
            foreach (string s in items) cb.Items.Add(s);
            cb.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
            A11y.LabelFor(cb, cap);
            cb.SelectionChanged += (s, e) => { if (cb.SelectedIndex >= 0) set(cb.SelectedIndex); };
            host.Children.Add(cb);
            return cb;
        }

        private Slider OptSlider(Panel host, string caption, int min, int max, int value, Func<int, string> fmt, Action<int> set, int step = 1)
        {
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock cap = OptCaption(caption, 0);
            cap.Margin = new Thickness(0);
            TextBlock val = ResFg(new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0) }, "AccentText");
            Grid.SetColumn(val, 1);
            row.Children.Add(cap);
            row.Children.Add(val);
            host.Children.Add(row);
            var sl = new Slider
            {
                Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)),
                TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = Math.Max(step, (max - min) / 10),
                Margin = new Thickness(0, 4, 0, 0)
            };
            A11y.LabelFor(sl, cap);
            val.Text = fmt((int)sl.Value);
            sl.ValueChanged += (s, e) => { int v = (int)Math.Round(sl.Value); val.Text = fmt(v); set(v); };
            host.Children.Add(sl);
            return sl;
        }

        private CheckBox OptCheck(Panel host, string caption, bool value, Action<bool> set)
        {
            var cb = new CheckBox { Content = caption, IsChecked = value, FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0) };
            cb.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            cb.Checked += (s, e) => set(true);
            cb.Unchecked += (s, e) => set(false);
            host.Children.Add(cb);
            return cb;
        }

        private static string Pct(int v) { return v + " %"; }

        private void OptChanged()
        {
            SaveStressCfg();
            UpdateStressPlanHint();
        }

        // ==================== Options of the selected test ====================
        private void BuildStressOptions()
        {
            if (_stressOptPanel == null) return;
            _stressOptPanel.Children.Clear();
            StressOptions o = StressCfg.Options;
            var p = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };

            switch (_stressPlan)
            {
                case StressPlanKind.CpuAllCore:
                {
                    OptCombo(p, Localizer.S("stress_opt.data_set"),
                        new[] { Localizer.S("stress_opt.dataset_small_long"), Localizer.S("stress_opt.dataset_medium_long"), Localizer.S("stress_opt.dataset_large_long") },
                        (int)o.CpuDataSet, i => { o.CpuDataSet = (CpuDataSet)i; OptChanged(); });
                    OptCombo(p, Localizer.S("stress_opt.mode"), new[] { Localizer.S("stress_opt.mode_normal"), Localizer.S("stress_opt.mode_extreme_long") },
                        (int)o.CpuMode, i => { o.CpuMode = (CpuMode)i; OptChanged(); });
                    OptCombo(p, Localizer.S("stress_opt.load_type"), new[] { Localizer.S("stress_opt.load_steady"), Localizer.S("stress_opt.load_variable_long") },
                        (int)o.CpuLoad, i => { o.CpuLoad = (CpuLoadType)i; OptChanged(); });
                    OptCombo(p, Localizer.S("stress_opt.instructions"), InstrItems(), (int)o.CpuInstr, i => { o.CpuInstr = (CpuInstr)i; OptChanged(); });
                    var fixedHost = new StackPanel();
                    OptCombo(p, Localizer.S("stress_opt.threads"), new[] { Localizer.F("stress_opt.threads_auto", Environment.ProcessorCount), Localizer.S("stress_opt.threads_fixed") },
                        (int)o.CpuThreadMode, i =>
                        {
                            o.CpuThreadMode = (CpuThreadMode)i;
                            fixedHost.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
                            OptChanged();
                        });
                    OptSlider(fixedHost, Localizer.S("stress_opt.thread_count"), 1, Math.Max(2, Environment.ProcessorCount * 2),
                        o.CpuThreads > 0 ? o.CpuThreads : StressPlanner.PhysicalCores, v => v.ToString(), v => { o.CpuThreads = v; OptChanged(); });
                    fixedHost.Visibility = o.CpuThreadMode == CpuThreadMode.Fixed ? Visibility.Visible : Visibility.Collapsed;
                    p.Children.Add(fixedHost);
                    p.Children.Add(OptHint(Localizer.S("stress_opt.cpu_hint")));
                    break;
                }
                case StressPlanKind.CpuPerCore:
                {
                    if (Topology.Hybrid)
                        OptCombo(p, Localizer.S("stress_opt.cores"),
                            new[] { Localizer.S("stress_opt.cores_all"), Localizer.F("stress_opt.cores_p_long", Topology.PCoreCount), Localizer.F("stress_opt.cores_e_long", Topology.ECoreCount) },
                            (int)o.CoreSet, i => { o.CoreSet = (CoreSet)i; OptChanged(); });
                    if (Topology.Cores.Any(c => c.Logicals.Count > 1))
                        OptCombo(p, Localizer.S("stress_opt.threads_per_core"), new[] { "1", Localizer.S("stress_opt.smt2_long") },
                            o.ThreadsPerCore - 1, i => { o.ThreadsPerCore = i + 1; OptChanged(); });
                    OptCombo(p, Localizer.S("stress_opt.instructions"), InstrItems(), (int)o.CoreInstr, i => { o.CoreInstr = (CpuInstr)i; OptChanged(); });
                    break;
                }
                case StressPlanKind.Ram:
                case StressPlanKind.CpuRam:
                {
                    RamPreset[] presets = { RamPreset.Standard, RamPreset.Extreme, RamPreset.Walking, RamPreset.BitFade, RamPreset.Spike, RamPreset.Heat };
                    TextBlock desc = OptHint("");
                    var fadeHost = new StackPanel();
                    Action refresh = () =>
                    {
                        desc.Text = Localizer.S(StressText.RamPresetDescKey(o.RamPreset));
                        fadeHost.Visibility = o.RamPreset == RamPreset.BitFade ? Visibility.Visible : Visibility.Collapsed;
                    };
                    OptCombo(p, Localizer.S("stress_opt.preset"), presets.Select(StressText.RamPresetName).ToArray(), Array.IndexOf(presets, o.RamPreset),
                        i => { o.RamPreset = presets[i]; refresh(); OptChanged(); });
                    p.Children.Add(desc);
                    OptSlider(fadeHost, Localizer.S("stress_opt.bitfade_wait_caption"), 1, 60, o.BitFadeMinutes, v => v + " min", v => { o.BitFadeMinutes = v; OptChanged(); });
                    p.Children.Add(fadeHost);
                    OptSlider(p, Localizer.S("stress_opt.memory_share"), 50, 95, o.RamPercent, Pct, v => { o.RamPercent = v; OptChanged(); });
                    OptSlider(p, Localizer.S("stress_opt.memory_threads"), 0, Math.Min(64, Environment.ProcessorCount), o.RamThreads,
                        v => v == 0 ? Localizer.S("stress_opt.auto") : v.ToString(), v => { o.RamThreads = v; OptChanged(); });
                    refresh();
                    break;
                }
                case StressPlanKind.Linpack:
                    OptSlider(p, Localizer.S("stress_opt.memory_share"), 5, 60, o.LinpackPercent, Pct, v => { o.LinpackPercent = v; OptChanged(); });
                    OptCombo(p, Localizer.S("stress_opt.threads"), new[] { Localizer.F("stress_opt.threads_physical", StressPlanner.PhysicalCores), Localizer.F("stress_opt.threads_logical", Environment.ProcessorCount) },
                        o.LinpackAllThreads ? 1 : 0, i => { o.LinpackAllThreads = i == 1; OptChanged(); });
                    break;
                case StressPlanKind.GpuCompute:
                    BuildGpuOptions(p, o);
                    break;
                case StressPlanKind.Vram:
                    OptSlider(p, Localizer.S("stress_opt.vram_share"), 20, 90, o.VramPercent, Pct, v => { o.VramPercent = v; OptChanged(); });
                    break;
                case StressPlanKind.Disk:
                {
                    List<string> drives = StressPlanner.FixedDrives();
                    string cur = StressPlanner.DriveOf(o.DiskDrive);
                    string[] labels = drives.Select(d =>
                    {
                        try { var di = new System.IO.DriveInfo(d + "\\"); return d + " — " + Localizer.F("stress_opt.drive_free", StressText.Gb(di.AvailableFreeSpace)); }
                        catch { return d; }
                    }).ToArray();
                    OptCombo(p, Localizer.S("stress_opt.drive"), labels, Math.Max(0, drives.IndexOf(cur)),
                        i => { o.DiskDrive = drives[i] == StressPlanner.TestDrive ? null : drives[i]; OptChanged(); });
                    OptSlider(p, Localizer.S("stress_opt.file_size"), 1, 256, o.DiskGb, v => v + " " + Localizer.S("stress_text.gb"), v => { o.DiskGb = v; OptChanged(); });
                    p.Children.Add(OptHint(Localizer.S("stress_opt.disk_hint")));
                    break;
                }
                case StressPlanKind.Custom:
                    BuildCustomEditor(p);
                    break;
                default:
                    if (StressPlanner.IsCertificate(_stressPlan))
                    {
                        CertLevel[] levels = { CertLevel.Bronze, CertLevel.Silver, CertLevel.Gold, CertLevel.Platinum };
                        OptCombo(p, Localizer.S("stress_opt.level"),
                            levels.Select(l => StressText.LevelName(l) + " (" + FormatStressDuration(StressPlanner.CertMinutes(_stressPlan, l) * 60) + ")").ToArray(),
                            (int)StressCfg.CertLevel, i => { StressCfg.CertLevel = levels[i]; OptChanged(); });
                    }
                    break;
            }
            if (p.Children.Count > 0)
            {
                _stressOptPanel.Children.Add(OptCaption(Localizer.S("stress_opt.options"), 0));
                _stressOptPanel.Children.Add(p);
            }
        }

        private static string[] InstrItems()
        {
            return new[] { Localizer.S("stress_opt.instr_mixed"), Localizer.S("stress_opt.instr_simd") + " (" + CpuWork.SimdLabel + ")", Localizer.S("stress_opt.instr_integer") };
        }

        private void BuildGpuOptions(StackPanel p, StressOptions o)
        {
            var host = new StackPanel();
            Action rebuild = null;
            rebuild = () =>
            {
                host.Children.Clear();
                switch (o.GpuMode)
                {
                    case GpuLoadMode.Variable:
                        OptSlider(host, Localizer.S("stress_opt.gpu_from"), 10, 100, o.GpuIntensity1, Pct, v => { o.GpuIntensity1 = v; OptChanged(); }, 5);
                        OptSlider(host, Localizer.S("stress_opt.gpu_to"), 0, 100, o.GpuIntensity2, Pct, v => { o.GpuIntensity2 = v; OptChanged(); }, 5);
                        OptSlider(host, Localizer.S("stress_opt.gpu_step"), 1, 50, o.GpuStep, Pct, v => { o.GpuStep = v; OptChanged(); });
                        OptSlider(host, Localizer.S("stress_opt.gpu_every"), 2, 120, o.GpuStepSec, v => v + " s", v => { o.GpuStepSec = v; OptChanged(); });
                        break;
                    case GpuLoadMode.Switch:
                        OptSlider(host, Localizer.S("stress_opt.gpu_first"), 10, 100, o.GpuIntensity1, Pct, v => { o.GpuIntensity1 = v; OptChanged(); }, 5);
                        OptSlider(host, Localizer.S("stress_opt.gpu_second"), 0, 100, o.GpuIntensity2, Pct, v => { o.GpuIntensity2 = v; OptChanged(); }, 5);
                        OptSlider(host, Localizer.S("stress_opt.gpu_interval"), 200, 5000, o.GpuSwitchMs, v => v + " ms", v => { o.GpuSwitchMs = v; OptChanged(); }, 100);
                        break;
                    default:
                        OptSlider(host, Localizer.S("stress_opt.gpu_intensity"), 10, 100, o.GpuIntensity1, Pct, v => { o.GpuIntensity1 = v; OptChanged(); }, 5);
                        break;
                }
                host.Children.Add(OptHint(Localizer.S(o.GpuMode == GpuLoadMode.Switch ? "stress_opt.gpu_hint_switch" : o.GpuMode == GpuLoadMode.Variable ? "stress_opt.gpu_hint_variable" : "stress_opt.gpu_hint_steady")));
            };
            OptCombo(p, Localizer.S("stress_opt.gpu_shape"),
                new[] { Localizer.S("stress_opt.gpu_mode_steady"), Localizer.S("stress_opt.gpu_mode_variable"), Localizer.S("stress_opt.gpu_mode_switch") },
                (int)o.GpuMode, i => { o.GpuMode = (GpuLoadMode)i; rebuild(); OptChanged(); });
            rebuild();
            p.Children.Add(host);
        }

        // ==================== Custom schedule ====================
        private static readonly StressStageKind[] CustomKinds =
        {
            StressStageKind.CpuAllCore, StressStageKind.CpuPerCore, StressStageKind.Linpack, StressStageKind.Ram, StressStageKind.CpuRam,
            StressStageKind.GpuCompute, StressStageKind.Vram, StressStageKind.Power, StressStageKind.Transient, StressStageKind.Disk, StressStageKind.Monitor
        };

        private void BuildCustomEditor(StackPanel p)
        {
            List<CustomStep> steps = StressCfg.Custom;
            p.Children.Add(OptHint(Localizer.S("stress_opt.custom_hint")));
            for (int idx = 0; idx < steps.Count; idx++)
            {
                int i = idx;
                CustomStep step = steps[i];
                var card = ResBorder(ResBg(new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 8, 8), Margin = new Thickness(0, 8, 0, 0) }, "BgSubtle"), "BorderCard");
                var col = new StackPanel();
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var kind = new ComboBox { Margin = new Thickness(0, 0, 6, 0) };
                foreach (StressStageKind k in CustomKinds) kind.Items.Add((i + 1) + ". " + StressText.StageName(k));
                kind.SelectedIndex = Math.Max(0, Array.IndexOf(CustomKinds, step.Kind));
                System.Windows.Automation.AutomationProperties.SetName(kind, Localizer.F("stress_opt.custom_step", i + 1));
                kind.SelectionChanged += (s, e) => { if (kind.SelectedIndex >= 0) { step.Kind = CustomKinds[kind.SelectedIndex]; OptChanged(); } };
                top.Children.Add(kind);
                Button up = CreateFlatButton("↑", "BgCard", "TextSecondary", "BorderCard", new Thickness(8, 2, 8, 2), 12);
                up.IsEnabled = i > 0;
                up.Margin = new Thickness(0, 0, 4, 0);
                System.Windows.Automation.AutomationProperties.SetName(up, Localizer.S("stress_opt.move_up"));
                up.Click += (s, e) => { steps.RemoveAt(i); steps.Insert(i - 1, step); OptChanged(); BuildStressOptions(); };
                Grid.SetColumn(up, 1);
                top.Children.Add(up);
                Button del = CreateFlatButton("✕", "BgCard", "DangerFg", "BorderCard", new Thickness(8, 2, 8, 2), 12);
                System.Windows.Automation.AutomationProperties.SetName(del, Localizer.S("stress_opt.remove"));
                del.Click += (s, e) => { steps.RemoveAt(i); OptChanged(); BuildStressOptions(); };
                Grid.SetColumn(del, 2);
                top.Children.Add(del);
                col.Children.Add(top);
                OptSlider(col, Localizer.S("stress.duration"), 1, 240, Math.Max(1, step.Minutes), v => FormatStressDuration(v * 60), v => { step.Minutes = v; OptChanged(); });
                card.Child = col;
                p.Children.Add(card);
            }
            var add = CreateFlatButton("+ " + Localizer.S("stress_opt.add_test"), "BgSubtle", "AccentText", "BorderCard", new Thickness(10, 5, 10, 5), 12);
            add.Margin = new Thickness(0, 10, 0, 0);
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.IsEnabled = steps.Count < 40;
            add.Click += (s, e) =>
            {
                steps.Add(new CustomStep { Kind = steps.Count == 0 ? StressStageKind.CpuAllCore : CustomKinds[(Array.IndexOf(CustomKinds, steps.Last().Kind) + 1) % CustomKinds.Length], Minutes = 10 });
                OptChanged();
                BuildStressOptions();
            };
            p.Children.Add(add);
        }

        // ==================== Safety & behaviour ====================
        private UIElement BuildStressSafetyPanel()
        {
            _stressSafetyPanel = new StackPanel();
            RefreshStressSafetyLabels();
            return _stressSafetyPanel;
        }

        private void RefreshStressSafetyLabels()
        {
            if (_stressSafetyPanel == null) return;
            StressSettings c = StressCfg;
            Panel p = _stressSafetyPanel;
            p.Children.Clear();
            p.Children.Add(OptCaption(Localizer.S("stress_opt.safety"), 0));
            OptCheck(p, Localizer.S("stress_opt.stop_on_error"), c.StopOnError, v => { c.StopOnError = v; SaveStressCfg(); });
            OptCheck(p, Localizer.S("stress_opt.stop_on_whea"), c.StopOnWhea, v => { c.StopOnWhea = v; SaveStressCfg(); });
            OptSlider(p, Localizer.S("stress_opt.cpu_crit"), 70, 110, c.CpuCritC, v => v + " °C", v => { c.CpuCritC = v; SaveStressCfg(); });
            OptSlider(p, Localizer.S("stress_opt.gpu_crit"), 60, 105, c.GpuCritC, v => v + " °C", v => { c.GpuCritC = v; SaveStressCfg(); });
            OptCheck(p, Localizer.S("stress_opt.sound"), c.Sound, v => { c.Sound = v; SaveStressCfg(); });
            OptCheck(p, Localizer.S("stress_opt.auto_monitor"), c.AutoMonitor, v => { c.AutoMonitor = v; SaveStressCfg(); });
            OptCheck(p, Localizer.S("stress_opt.record_csv"), c.RecordCsv, v => { c.RecordCsv = v; SaveStressCfg(); });
        }
    }
}
