using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinCrashDoctor.Stress;

namespace WinCrashDoctor
{
    /// <summary>
    /// Stability test › Benchmarks: CPU single / multi thread, memory bandwidth, cache and memory latency, storage.
    /// Every result is compared with the previous run and the best one on this PC (after a BIOS update, a memory
    /// overclock or a new cooler, the numbers say whether it helped).
    /// </summary>
    public partial class MainWindow
    {
        private readonly CheckBox[] _benchChecks = new CheckBox[5];
        private ComboBox _cbBenchDrive;
        private TextBlock _lblBenchCaption, _lblBenchHint, _lblBenchStatus, _lblBenchDrive, _lblBenchResultsTitle;
        private Button _btnBenchRun, _btnBenchStop;
        private ProgressBar _pbBench;
        private StackPanel _benchResultsPanel;
        private volatile bool _benchRunning, _benchCancel;
        private List<string> _benchDrives;
        private BenchRecord _benchCurrent;

        private FrameworkElement BuildBenchView()
        {
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border left = StressCard(new Thickness(0), new Thickness(18, 16, 18, 16));
            var ls = new StackPanel();
            _lblBenchCaption = ResFg(new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) }, "TextSecondary");
            ls.Children.Add(_lblBenchCaption);
            for (int i = 0; i < 5; i++)
            {
                _benchChecks[i] = new CheckBox { IsChecked = i < 4, FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0) };
                _benchChecks[i].SetResourceReference(Control.ForegroundProperty, "TextPrimary");
                ls.Children.Add(_benchChecks[i]);
            }
            _lblBenchDrive = ResFg(new TextBlock { FontSize = 12, Margin = new Thickness(22, 6, 0, 4) }, "TextSecondary");
            ls.Children.Add(_lblBenchDrive);
            _cbBenchDrive = new ComboBox { Margin = new Thickness(22, 0, 0, 0) };
            A11y.LabelFor(_cbBenchDrive, _lblBenchDrive);
            ls.Children.Add(_cbBenchDrive);
            _lblBenchHint = ResFg(new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0), LineHeight = 16 }, "TextMuted");
            ls.Children.Add(_lblBenchHint);

            var btnRow = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            _btnBenchRun = CreateFlatButton("", "Accent", "OnAccent", "Accent", new Thickness(12, 9, 12, 9), 13);
            _btnBenchRun.Click += async (s, e) => await RunBenchmarks();
            btnRow.Children.Add(_btnBenchRun);
            _btnBenchStop = CreateFlatButton("", "BgSubtle", "TextPrimary", "BorderCard", new Thickness(10, 9, 10, 9), 12.5);
            _btnBenchStop.IsEnabled = false;
            _btnBenchStop.Click += (s, e) => { _benchCancel = true; _btnBenchStop.IsEnabled = false; };
            Grid.SetColumn(_btnBenchStop, 2);
            btnRow.Children.Add(_btnBenchStop);
            ls.Children.Add(btnRow);
            _pbBench = ResBg(new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, BorderThickness = new Thickness(0), Margin = new Thickness(0, 12, 0, 0) }, "BgSubtle");
            _pbBench.SetResourceReference(ProgressBar.ForegroundProperty, "Accent");
            ls.Children.Add(_pbBench);
            _lblBenchStatus = ResFg(new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) }, "TextSecondary");
            ls.Children.Add(_lblBenchStatus);
            left.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = ls };
            body.Children.Add(left);

            Border right = StressCard(new Thickness(0), new Thickness(18, 14, 12, 14));
            var rs = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            _lblBenchResultsTitle = ResFg(new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) }, "TextPrimary");
            rs.Children.Add(_lblBenchResultsTitle);
            _benchResultsPanel = new StackPanel();
            rs.Children.Add(_benchResultsPanel);
            right.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rs };
            Grid.SetColumn(right, 2);
            body.Children.Add(right);
            return body;
        }

        private void RefreshBenchLabels()
        {
            if (_lblBenchCaption == null) return;
            _lblBenchCaption.Text = Localizer.S("bench.what");
            string[] names = { Localizer.S("bench.kind_cpu_single"), Localizer.S("bench.kind_cpu_multi"), Localizer.S("bench.kind_memory"), Localizer.S("bench.kind_latency"), Localizer.S("bench.kind_storage") };
            for (int i = 0; i < 5; i++) _benchChecks[i].Content = names[i];
            _lblBenchDrive.Text = Localizer.S("stress_opt.drive");
            _lblBenchHint.Text = Localizer.S("bench.hint");
            _btnBenchRun.Content = Localizer.S("bench.run");
            _btnBenchStop.Content = Localizer.S("stress.stop");
            _benchDrives = StressPlanner.FixedDrives();
            int sel = Math.Max(0, _cbBenchDrive.SelectedIndex);
            _cbBenchDrive.Items.Clear();
            foreach (string d in _benchDrives) _cbBenchDrive.Items.Add(d);
            _cbBenchDrive.SelectedIndex = Math.Min(sel, _benchDrives.Count - 1);
            if (!_benchRunning) _lblBenchStatus.Text = "";
            RenderBenchResults();
        }

        private async Task RunBenchmarks()
        {
            if (_benchRunning || _stressRunner.IsRunning) return;
            var kinds = new List<BenchKind>();
            for (int i = 0; i < 5; i++) if (_benchChecks[i].IsChecked == true) kinds.Add((BenchKind)i);
            if (kinds.Count == 0) return;
            string drive = _cbBenchDrive.SelectedIndex >= 0 && _benchDrives != null ? _benchDrives[_cbBenchDrive.SelectedIndex] : null;

            _benchRunning = true;
            _benchCancel = false;
            _btnBenchRun.IsEnabled = false;
            _btnBenchStop.IsEnabled = true;
            _btnStartStress.IsEnabled = false;
            foreach (CheckBox c in _benchChecks) c.IsEnabled = false;
            _pbBench.Value = 0;
            var rec = new BenchRecord { Time = DateTime.Now, Results = new List<BenchResult>() };
            _benchCurrent = rec;
            RenderBenchResults();
            try
            {
                var p = new Bench.Progress
                {
                    Cancelled = () => _benchCancel,
                    Status = s => Dispatcher.BeginInvoke(new Action(() => _lblBenchStatus.Text = s))
                };
                for (int i = 0; i < kinds.Count && !_benchCancel; i++)
                {
                    BenchKind k = kinds[i];
                    List<BenchResult> res = await Task.Run(() =>
                    {
                        try { return Bench.Run(k, p, drive); }
                        catch (Exception ex) { Log.Warn(ex); return new List<BenchResult>(); }
                    });
                    rec.Results.AddRange(res);
                    _pbBench.Value = (i + 1) * 100.0 / kinds.Count;
                    RenderBenchResults();
                }
                if (rec.Results.Count > 0 && !_benchCancel)
                {
                    try { rec.Cpu = SysInfoCpuName(); } catch { }
                    History.AddBenchmark(rec);
                }
                _lblBenchStatus.Text = _benchCancel ? Localizer.S("stress.stopped") : Localizer.S("bench.done");
            }
            finally
            {
                _benchRunning = false;
                _benchCurrent = null;
                _btnBenchRun.IsEnabled = !_stressRunner.IsRunning;
                _btnBenchStop.IsEnabled = false;
                _btnStartStress.IsEnabled = !_stressRunner.IsRunning;
                foreach (CheckBox c in _benchChecks) c.IsEnabled = true;
                RenderBenchResults(_benchCancel ? rec : null);
            }
        }

        private static string SysInfoCpuName()
        {
            using (var s = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_Processor"))
                foreach (System.Management.ManagementObject mo in s.Get()) return Convert.ToString(mo["Name"]).Trim();
            return null;
        }

        private static readonly Dictionary<string, string> BenchKeys = new Dictionary<string, string>
        {
            { "cpu.single.int", "bench.r_cpu_single_int" }, { "cpu.single.simd", "bench.r_cpu_single_simd" },
            { "cpu.multi.int", "bench.r_cpu_multi_int" }, { "cpu.multi.simd", "bench.r_cpu_multi_simd" },
            { "mem.read", "bench.r_mem_read" }, { "mem.write", "bench.r_mem_write" }, { "mem.copy", "bench.r_mem_copy" },
            { "lat.l1", "bench.r_lat_l1" }, { "lat.l2", "bench.r_lat_l2" }, { "lat.l3", "bench.r_lat_l3" }, { "lat.ram", "bench.r_lat_ram" },
            { "bw.l1", "bench.r_bw_l1" }, { "bw.l2", "bench.r_bw_l2" }, { "bw.l3", "bench.r_bw_l3" }, { "bw.ram", "bench.r_bw_ram" },
            { "disk.seq.write", "bench.r_disk_seq_write" }, { "disk.seq.read", "bench.r_disk_seq_read" },
            { "disk.4k.read", "bench.r_disk_4k_read" }, { "disk.4k.write", "bench.r_disk_4k_write" }, { "disk.4k.read.q8", "bench.r_disk_4k_read_q8" }
        };

        private static string BenchName(string id) { string k; return BenchKeys.TryGetValue(id, out k) ? Localizer.S(k) : id; }

        private static string BenchValue(BenchResult r)
        {
            string f = r.Value >= 1000 ? "N0" : (r.Value >= 100 ? "N1" : "N2");
            return r.Value.ToString(f, Localizer.Culture) + " " + r.Unit;
        }

        private void RenderBenchResults(BenchRecord shown = null)
        {
            if (_benchResultsPanel == null) return;
            _benchResultsPanel.Children.Clear();
            List<BenchRecord> history = History.Benchmarks();
            BenchRecord cur = shown ?? _benchCurrent ?? history.FirstOrDefault();
            if (cur == null)
            {
                _lblBenchResultsTitle.Text = Localizer.S("bench.results");
                _benchResultsPanel.Children.Add(OptHint(Localizer.S("bench.none_yet")));
                return;
            }
            _lblBenchResultsTitle.Text = Localizer.S("bench.results") + " · " + cur.Time.ToString("g", Localizer.Culture);
            List<BenchRecord> older = history.Where(h => h.Time < cur.Time.AddSeconds(-1)).ToList();

            var grid = new Grid();
            string[] heads = { Localizer.S("bench.col_test"), Localizer.S("bench.col_result"), "", Localizer.S("bench.col_previous"), Localizer.S("bench.col_best") };
            double[] widths = { 2.0, 1.15, 1.1, 1.4, 1.15 };
            foreach (double w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < heads.Length; c++)
            {
                var h = ResFg(new TextBlock { Text = heads[c], FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 6) }, "TextSecondary");
                Grid.SetColumn(h, c);
                grid.Children.Add(h);
            }
            BenchKind? lastKind = null;
            foreach (BenchResult r in cur.Results)
            {
                if (lastKind != r.Kind)
                {
                    lastKind = r.Kind;
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var sec = ResFg(new TextBlock { Text = Localizer.S(KindKey(r.Kind)), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) }, "AccentText");
                    Grid.SetRow(sec, grid.RowDefinitions.Count - 1);
                    Grid.SetColumnSpan(sec, 5);
                    grid.Children.Add(sec);
                }
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int row = grid.RowDefinitions.Count - 1;
                BenchResult prev = older.SelectMany(h => h.Results.Where(x => x.Id == r.Id)).FirstOrDefault();
                BenchResult best = history.SelectMany(h => h.Results.Where(x => x.Id == r.Id)).Concat(new[] { r })
                                          .OrderBy(x => r.LowerIsBetter ? x.Value : -x.Value).FirstOrDefault();
                AddBenchCell(grid, row, 0, BenchName(r.Id), "TextPrimary", false);
                AddBenchCell(grid, row, 1, BenchValue(r), "TextPrimary", true);
                if (best != null && best.Value > 0 && r.Value > 0)
                    AddBenchBar(grid, row, r.LowerIsBetter ? best.Value / r.Value : r.Value / best.Value);
                if (prev != null && prev.Value > 0)
                {
                    double delta = (r.Value - prev.Value) / prev.Value * 100.0;
                    bool better = r.LowerIsBetter ? delta < 0 : delta > 0;
                    string tone = Math.Abs(delta) < 2 ? "TextMuted" : (better ? "SuccessFg" : "DangerFg");
                    AddBenchCell(grid, row, 3, BenchValue(prev) + "  " + (delta >= 0 ? "+" : "") + delta.ToString("0.0", Localizer.Culture) + " %", tone, true);
                }
                else AddBenchCell(grid, row, 3, "—", "TextMuted", false);
                AddBenchCell(grid, row, 4, best != null ? BenchValue(best) : "—", best != null && Math.Abs(best.Value - r.Value) < 1e-9 ? "SuccessFg" : "TextSecondary", true);
            }
            _benchResultsPanel.Children.Add(grid);
            if (!string.IsNullOrEmpty(cur.Cpu))
                _benchResultsPanel.Children.Add(OptHint(cur.Cpu));
        }

        private static string KindKey(BenchKind k)
        {
            switch (k)
            {
                case BenchKind.CpuSingle: return "bench.kind_cpu_single";
                case BenchKind.CpuMulti: return "bench.kind_cpu_multi";
                case BenchKind.Memory: return "bench.kind_memory";
                case BenchKind.Latency: return "bench.kind_latency";
                default: return "bench.kind_storage";
            }
        }

        /// <summary>Gradient bar: this result as a share of the best one on this PC.</summary>
        private void AddBenchBar(Grid g, int row, double ratio)
        {
            ratio = Math.Max(0.03, Math.Min(1, ratio));
            var track = ResBg(new Border { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) }, "BgSubtle");
            var inner = new Grid();
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio + 1e-6, GridUnitType.Star) });
            var fill = new LinearGradientBrush(ArcGauge.ColorOf(GetBrush("ChartPower"), Colors.SlateBlue), ArcGauge.ColorOf(GetBrush("ChartSeries4"), Colors.Coral), 0);
            fill.Freeze();
            inner.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = fill });
            track.Child = inner;
            Grid.SetRow(track, row);
            Grid.SetColumn(track, 2);
            g.Children.Add(track);
        }

        private void AddBenchCell(Grid g, int row, int col, string text, string fg, bool mono)
        {
            var t = ResFg(new TextBlock { Text = text, FontSize = 12.5, Margin = new Thickness(0, 3, 8, 3), TextWrapping = TextWrapping.Wrap }, fg);
            if (mono) t.FontFamily = Ds.MonoFont;
            Grid.SetRow(t, row);
            Grid.SetColumn(t, col);
            g.Children.Add(t);
        }
    }
}
