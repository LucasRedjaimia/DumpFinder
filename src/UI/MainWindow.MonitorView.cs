using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using WinCrashDoctor.Stress;

namespace WinCrashDoctor
{
    /// <summary>One line of the sensor table.</summary>
    public sealed class SensorRow : INotifyPropertyChanged
    {
        private bool _plot;
        private string _value, _min, _max, _avg;
        public string Id { get; set; }
        public SensorKind Kind { get; set; }
        public string Hardware { get; set; }
        public string Name { get; set; }
        public string Value { get { return _value; } set { if (_value != value) { _value = value; On("Value"); } } }
        public string Min { get { return _min; } set { if (_min != value) { _min = value; On("Min"); } } }
        public string Max { get { return _max; } set { if (_max != value) { _max = value; On("Max"); } } }
        public string Avg { get { return _avg; } set { if (_avg != value) { _avg = value; On("Avg"); } } }
        public bool Plot { get { return _plot; } set { if (_plot != value) { _plot = value; On("Plot"); } } }
        public event PropertyChangedEventHandler PropertyChanged;
        private void On(string p) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(p)); }
    }

    /// <summary>
    /// Stability test › Monitoring: every sensor LibreHardwareMonitor reads (CPU, GPU, motherboard, memory, drives,
    /// power supply), with min / max / average since the last reset, a category filter and a graph of the sensors
    /// ticked in the table. Runs only while the view is shown (or a test runs).
    /// </summary>
    public partial class MainWindow
    {
        private readonly ObservableCollection<SensorRow> _monitorRows = new ObservableCollection<SensorRow>();
        private readonly Dictionary<string, SensorRow> _monitorById = new Dictionary<string, SensorRow>();
        private readonly Dictionary<string, List<double>> _monitorHistory = new Dictionary<string, List<double>>();
        private readonly Dictionary<string, SensorValue> _monitorLast = new Dictionary<string, SensorValue>();
        private SensorHub.Lease _monitorLease, _monitorFullLease;
        private DataGrid _monitorGrid;
        private ComboBox _cbMonitorFilter;
        private TextBlock _lblMonitorFilter, _lblMonitorState, _lblMonitorChartHint;
        private Button _btnMonitorFull, _btnMonitorReset, _btnMonitorFolder;
        private Canvas _monitorCanvas;
        private WrapPanel _monitorLegend;
        private int _monitorPending;
        private const int MonitorHistory = 300;
        private static readonly string[] MonitorSeriesBrushes = { "ChartPower", "ChartTemp", "ChartSeries3", "ChartSeries4" };

        private FrameworkElement BuildMonitorView()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 150 });

            // Toolbar
            Border bar = StressCard(new Thickness(0, 0, 0, 12), new Thickness(14, 10, 14, 10));
            var tb = new Grid();
            tb.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tb.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lblMonitorState = ResFg(new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }, "TextSecondary");
            tb.Children.Add(_lblMonitorState);
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            _lblMonitorFilter = ResFg(new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, "TextSecondary");
            tools.Children.Add(_lblMonitorFilter);
            _cbMonitorFilter = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            A11y.LabelFor(_cbMonitorFilter, _lblMonitorFilter);
            _cbMonitorFilter.SelectionChanged += (s, e) => { if (!_suppressDropdownEvents) ApplyMonitorFilter(); };
            tools.Children.Add(_cbMonitorFilter);
            _btnMonitorReset = CreateFlatButton("", "BgSubtle", "TextPrimary", "BorderCard", new Thickness(10, 5, 10, 5), 12);
            _btnMonitorReset.Margin = new Thickness(0, 0, 8, 0);
            _btnMonitorReset.Click += (s, e) => { SensorHub.Instance.ResetStats(); };
            tools.Children.Add(_btnMonitorReset);
            _btnMonitorFull = CreateFlatButton("", "Accent", "OnAccent", "Accent", new Thickness(10, 5, 10, 5), 12);
            _btnMonitorFull.Margin = new Thickness(0, 0, 8, 0);
            _btnMonitorFull.Click += (s, e) => RequestFullSensors();
            tools.Children.Add(_btnMonitorFull);
            _btnMonitorFolder = CreateFlatButton("", "BgSubtle", "AccentText", "BorderCard", new Thickness(10, 5, 10, 5), 12);
            _btnMonitorFolder.Click += (s, e) =>
            {
                try { System.IO.Directory.CreateDirectory(SensorCsv.Folder); System.Diagnostics.Process.Start("explorer.exe", "\"" + SensorCsv.Folder + "\""); }
                catch (Exception ex) { Log.Warn(ex); }
            };
            tools.Children.Add(_btnMonitorFolder);
            Grid.SetColumn(tools, 1);
            tb.Children.Add(tools);
            bar.Child = tb;
            root.Children.Add(bar);

            // Table
            Border tableCard = StressCard(new Thickness(0, 0, 0, 12), new Thickness(2));
            _monitorGrid = BuildSensorGrid();
            tableCard.Child = _monitorGrid;
            Grid.SetRow(tableCard, 1);
            root.Children.Add(tableCard);

            // Graph of the ticked sensors
            Border chart = StressCard(new Thickness(0), new Thickness(14, 10, 14, 12));
            var cg = new Grid();
            cg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var legendHost = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            _monitorLegend = new WrapPanel();
            legendHost.Children.Add(_monitorLegend);
            _lblMonitorChartHint = ResFg(new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }, "TextMuted");
            legendHost.Children.Add(_lblMonitorChartHint);
            cg.Children.Add(legendHost);
            _monitorCanvas = ResBg(new Canvas { ClipToBounds = true }, "ChartBg");
            _monitorCanvas.SizeChanged += (s, e) => RedrawMonitorChart();
            Grid.SetRow(_monitorCanvas, 1);
            cg.Children.Add(_monitorCanvas);
            chart.Child = cg;
            Grid.SetRow(chart, 2);
            root.Children.Add(chart);

            ICollectionView view = CollectionViewSource.GetDefaultView(_monitorRows);
            view.Filter = o => MonitorFilterMatch(o as SensorRow);
            return root;
        }

        private DataGrid BuildSensorGrid()
        {
            var g = new DataGrid
            {
                ItemsSource = _monitorRows,
                AutoGenerateColumns = false,
                IsReadOnly = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserReorderColumns = false,
                CanUserResizeRows = false,
                SelectionMode = DataGridSelectionMode.Single,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                BorderThickness = new Thickness(0),
                RowHeight = 24,
                FontSize = 12,
                EnableRowVirtualization = true
            };
            g.SetResourceReference(Control.BackgroundProperty, "BgCard");
            g.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            g.SetResourceReference(DataGrid.RowBackgroundProperty, "BgCard");
            g.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "BgSubtle");
            g.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "BorderCard");
            System.Windows.Automation.AutomationProperties.SetName(g, "Sensors");

            var header = new Style(typeof(DataGridColumnHeader));
            header.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("BgSubtle")));
            header.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextSecondary")));
            header.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("BorderCard")));
            header.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            header.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 5, 8, 5)));
            header.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            g.ColumnHeaderStyle = header;

            var cell = new Style(typeof(DataGridCell));
            cell.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            cell.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextPrimary")));
            cell.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
            var sel = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("AccentSoftBg")));
            sel.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextPrimary")));
            cell.Triggers.Add(sel);
            g.CellStyle = cell;

            // Plot column: a real check box (one click), bound two-way.
            var check = new FrameworkElementFactory(typeof(CheckBox));
            check.SetBinding(ToggleButton.IsCheckedProperty, new Binding("Plot") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            check.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, new Binding("Name"));
            check.AddHandler(ToggleButton.ClickEvent, new RoutedEventHandler((s, e) => Dispatcher.BeginInvoke(new Action(RedrawMonitorChart))));
            g.Columns.Add(new DataGridTemplateColumn { CellTemplate = new DataTemplate { VisualTree = check }, Width = new DataGridLength(34), Header = "✓" });
            _colMonHw = Col("Hardware", 1.3);
            _colMonName = Col("Name", 1.6);
            _colMonValue = Col("Value", 0.8, true);
            _colMonMin = Col("Min", 0.8, true);
            _colMonMax = Col("Max", 0.8, true);
            _colMonAvg = Col("Avg", 0.8, true);
            foreach (DataGridColumn c in new DataGridColumn[] { _colMonHw, _colMonName, _colMonValue, _colMonMin, _colMonMax, _colMonAvg }) g.Columns.Add(c);
            return g;
        }

        private DataGridTextColumn _colMonHw, _colMonName, _colMonValue, _colMonMin, _colMonMax, _colMonAvg;

        private static DataGridTextColumn Col(string path, double star, bool mono = false)
        {
            var c = new DataGridTextColumn { Binding = new Binding(path) { Mode = BindingMode.OneWay }, Width = new DataGridLength(star, DataGridLengthUnitType.Star), IsReadOnly = true };
            var st = new Style(typeof(TextBlock));
            st.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(6, 0, 6, 0)));
            st.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            st.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            if (mono) st.Setters.Add(new Setter(TextBlock.FontFamilyProperty, Ds.MonoFont));
            c.ElementStyle = st;
            return c;
        }

        private void RefreshMonitorLabels()
        {
            if (_cbMonitorFilter == null) return;
            _lblMonitorFilter.Text = Localizer.S("monitor.show");
            bool old = _suppressDropdownEvents;
            _suppressDropdownEvents = true;
            int sel = Math.Max(0, _cbMonitorFilter.SelectedIndex);
            _cbMonitorFilter.Items.Clear();
            foreach (string k in new[] { "monitor.filter_all", "monitor.filter_temperature", "monitor.filter_voltage", "monitor.filter_power", "monitor.filter_current", "monitor.filter_fan", "monitor.filter_clock", "monitor.filter_load", "monitor.filter_other" })
                _cbMonitorFilter.Items.Add(Localizer.S(k));
            _cbMonitorFilter.SelectedIndex = sel;
            _suppressDropdownEvents = old;
            _btnMonitorReset.Content = Localizer.S("monitor.reset");
            _btnMonitorFull.Content = Localizer.S("monitor.full");
            _btnMonitorFolder.Content = Localizer.S("monitor.logs");
            _colMonHw.Header = Localizer.S("monitor.col_hardware");
            _colMonName.Header = Localizer.S("monitor.col_sensor");
            _colMonValue.Header = Localizer.S("monitor.col_value");
            _colMonMin.Header = Localizer.S("monitor.col_min");
            _colMonMax.Header = Localizer.S("monitor.col_max");
            _colMonAvg.Header = Localizer.S("monitor.col_avg");
            UpdateMonitorState();
            RedrawMonitorChart();
        }

        private bool MonitorFilterMatch(SensorRow r)
        {
            if (r == null) return false;
            int f = _cbMonitorFilter != null ? _cbMonitorFilter.SelectedIndex : 0;
            switch (f)
            {
                case 1: return r.Kind == SensorKind.Temperature;
                case 2: return r.Kind == SensorKind.Voltage;
                case 3: return r.Kind == SensorKind.Power;
                case 4: return r.Kind == SensorKind.Current;
                case 5: return r.Kind == SensorKind.Fan;
                case 6: return r.Kind == SensorKind.Clock;
                case 7: return r.Kind == SensorKind.Load;
                case 8: return r.Kind == SensorKind.Data || r.Kind == SensorKind.Throughput || r.Kind == SensorKind.Other;
                default: return true;
            }
        }

        private void ApplyMonitorFilter()
        {
            CollectionViewSource.GetDefaultView(_monitorRows).Refresh();
        }

        // ==================== Live reading ====================
        private void SetMonitorActive(bool on)
        {
            SensorHub hub = SensorHub.Instance;
            if (on && _monitorLease == null)
            {
                hub.Ticked += OnMonitorTick;
                _monitorLease = hub.Acquire(false);
                UpdateMonitorState();
            }
            else if (!on && _monitorLease != null)
            {
                hub.Ticked -= OnMonitorTick;
                _monitorLease.Dispose();
                _monitorLease = null;
                if (_monitorFullLease != null) { _monitorFullLease.Dispose(); _monitorFullLease = null; }
            }
        }

        private void RequestFullSensors()
        {
            if (_monitorFullLease != null) return;
            _monitorFullLease = SensorHub.Instance.Acquire(true);
            UpdateMonitorState();
        }

        private void OnMonitorTick()
        {
            if (System.Threading.Interlocked.Exchange(ref _monitorPending, 1) == 1) return; // UI still busy with the previous one
            List<SensorValue> snap = SensorHub.Instance.Snapshot();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { UpdateMonitorRows(snap); }
                catch (Exception ex) { Log.Warn(ex); }
                finally { System.Threading.Interlocked.Exchange(ref _monitorPending, 0); }
            }));
        }

        private void UpdateMonitorRows(List<SensorValue> snap)
        {
            var seen = new HashSet<string>();
            foreach (SensorValue v in snap)
            {
                seen.Add(v.Id);
                SensorRow row;
                if (!_monitorById.TryGetValue(v.Id, out row))
                {
                    row = new SensorRow { Id = v.Id, Kind = v.Kind, Hardware = v.Hardware, Name = v.Name };
                    _monitorById[v.Id] = row;
                    _monitorRows.Add(row);
                }
                row.Value = v.Format(v.Value);
                row.Min = v.Format(v.Min);
                row.Max = v.Format(v.Max);
                row.Avg = v.Format(v.Avg);
                _monitorLast[v.Id] = v;
                List<double> h;
                if (!_monitorHistory.TryGetValue(v.Id, out h)) { h = new List<double>(); _monitorHistory[v.Id] = h; }
                h.Add(v.Value);
                if (h.Count > MonitorHistory) h.RemoveAt(0);
            }
            // Sensors that disappeared (helper stopped, device removed)
            foreach (SensorRow gone in _monitorRows.Where(r => !seen.Contains(r.Id)).ToList())
            {
                _monitorRows.Remove(gone);
                _monitorById.Remove(gone.Id);
                _monitorHistory.Remove(gone.Id);
                _monitorLast.Remove(gone.Id);
            }
            UpdateMonitorState();
            RedrawMonitorChart();
        }

        private void UpdateMonitorState()
        {
            if (_lblMonitorState == null) return;
            SensorHub hub = SensorHub.Instance;
            FullSensorState full = hub.Full;
            string state;
            switch (full)
            {
                case FullSensorState.Live: state = Localizer.S("monitor.state_full"); break;
                case FullSensorState.Starting: state = Localizer.S("monitor.state_starting"); break;
                case FullSensorState.Declined: state = Localizer.S("monitor.state_declined"); break;
                case FullSensorState.NoPawnIo: state = Localizer.S("monitor.state_no_pawnio"); break;
                case FullSensorState.Unavailable: state = Localizer.S("monitor.state_unavailable"); break;
                default: state = Localizer.S("monitor.state_basic"); break;
            }
            _lblMonitorState.Text = state + " · " + Localizer.F("monitor.sensors_read", _monitorRows.Count);
            bool pawn = CpuTempReader.PawnIoInstalled;
            _btnMonitorFull.Visibility = full == FullSensorState.Live ? Visibility.Collapsed : Visibility.Visible;
            _btnMonitorFull.IsEnabled = pawn && full != FullSensorState.Starting;
            _btnMonitorFull.ToolTip = pawn ? Localizer.S("monitor.full_tip") : Localizer.S("stress.needs_the_pawnio_driver_free_signed");
        }

        private void RedrawMonitorChart()
        {
            if (_monitorCanvas == null) return;
            _monitorCanvas.Children.Clear();
            _monitorLegend.Children.Clear();
            List<SensorRow> plotted = _monitorRows.Where(r => r.Plot).Take(4).ToList();
            _lblMonitorChartHint.Text = plotted.Count == 0 ? Localizer.S("monitor.chart_hint") : (_monitorRows.Count(r => r.Plot) > 4 ? Localizer.S("monitor.chart_max4") : "");
            _lblMonitorChartHint.Visibility = string.IsNullOrEmpty(_lblMonitorChartHint.Text) ? Visibility.Collapsed : Visibility.Visible;
            double w = _monitorCanvas.ActualWidth, h = _monitorCanvas.ActualHeight;
            if (w < 40 || h < 40) return;
            Brush grid = GetBrush("ChartGrid");
            for (int gl = 1; gl <= 3; gl++)
                _monitorCanvas.Children.Add(new Line { X1 = 0, Y1 = h * gl / 4.0, X2 = w, Y2 = h * gl / 4.0, Stroke = grid, StrokeThickness = 1 });

            for (int i = 0; i < plotted.Count; i++)
            {
                SensorRow r = plotted[i];
                string brush = MonitorSeriesBrushes[i];
                List<double> vals;
                if (!_monitorHistory.TryGetValue(r.Id, out vals) || vals.Count < 2) continue;
                // Each series on its own scale (min..max of its window), so different units share the chart.
                var valid = vals.Where(v => !double.IsNaN(v)).ToList();
                if (valid.Count < 2) continue;
                double lo = valid.Min(), hi = valid.Max();
                if (hi - lo < 1e-9) { lo -= 1; hi += 1; }
                double pad = (hi - lo) * 0.1;
                lo -= pad; hi += pad;
                var line = new Polyline { Stroke = GetBrush(brush), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
                int n = vals.Count;
                for (int k = 0; k < n; k++)
                {
                    double v = vals[k];
                    if (double.IsNaN(v)) continue;
                    double x = (MonitorHistory - n + k) * w / (MonitorHistory - 1);
                    double y = h - (v - lo) / (hi - lo) * h;
                    line.Points.Add(new Point(x, y));
                }
                _monitorCanvas.Children.Add(line);

                SensorValue last;
                _monitorLast.TryGetValue(r.Id, out last);
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2) };
                item.Children.Add(new Rectangle { Width = 10, Height = 10, Fill = GetBrush(brush), RadiusX = 2, RadiusY = 2, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
                item.Children.Add(ResFg(new TextBlock
                {
                    Text = r.Hardware + " · " + r.Name + " " + r.Value + (last != null ? "  (" + last.Format(lo + pad) + " – " + last.Format(hi - pad) + ")" : ""),
                    FontSize = 12
                }, "TextSecondary"));
                _monitorLegend.Children.Add(item);
            }
        }
    }
}
