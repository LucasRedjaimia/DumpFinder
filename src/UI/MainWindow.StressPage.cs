using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using WinCrashDoctor.Stress;

namespace WinCrashDoctor
{
    /// <summary>
    /// Hardware › Stability test. Four views: Tests (a catalog of tests on the left, a dashboard on the right: the
    /// selected test with its progress, live gauges, a chart or the results, and its settings / live log), Benchmarks,
    /// Monitoring (every sensor, min / max / average, graph) and System information.
    /// </summary>
    public partial class MainWindow
    {
        private readonly StressRunner _stressRunner = new StressRunner();
        private StressPlanKind _stressPlan = StressPlanKind.Quick;
        private StressSettings _stressSettings;
        private readonly List<StressSample> _stressSeries = new List<StressSample>();
        private int _stressStageShown = -1;
        private int _stressLastLogSec = -100;
        private bool _stressErrorSoundPlayed;
        private StressCapabilities _stressCaps;

        // Catalog (left rail)
        private StackPanel _stressRail;
        private readonly Dictionary<StressPlanKind, ClickableCard> _stressTiles = new Dictionary<StressPlanKind, ClickableCard>();

        // Hero
        private TextBlock _lblStressTitle, _lblStressSub;
        private TextBlock _stressHeroIcon, _lblStressPlanHint, _lblStressLast;
        private TextBlock _lblStressPhase, _lblStressStatus, _lblStressTimer, _lblStressPercent;
        private ScoreRing _stressRing;
        private WrapPanel _stressSteps;
        private Button _btnStartStress, _btnStopStress;

        // Settings side panel
        private TextBlock _lblStressCapsCaption, _lblStressCaps;
        private StackPanel _stressStageList;
        private StackPanel _stressDurationRow;
        private TextBlock _lblStressDuration, _valStressDuration;
        private Slider _slStressDuration;
        private CheckBox _chkStressCpuTemp;
        private TextBlock _lblStressCpuTempHint;
        private Expander _expStressSafety, _expStressPc;

        // Live side panel
        private readonly TextBlock[] _stTileTitles = new TextBlock[4];
        private readonly TextBlock[] _stTileVals = new TextBlock[4];
        private readonly TextBlock[] _stTileSubs = new TextBlock[4];
        private TextBox _txtStressLog;

        // Main panel: chart or results; side panel: settings or live
        private Border _stressChartCard, _stressResultsCard;
        private FrameworkElement _stressSettingsPane, _stressLivePane;
        private Button _btnStressViewChart, _btnStressViewResults, _btnStressSideSettings, _btnStressSideLive;
        private TextBlock _lblStressLegend;
        private AreaChart _stressChart;
        private StackPanel _stressResultsPanel;

        // Live gauges (Tests view and Monitoring view)
        private GaugeCard[] _stressGauges, _monitorGauges;
        private SensorHub.Lease _gaugeLease;
        private int _gaugePending;

        // Views of the page
        private readonly Button[] _stressTabBtns = new Button[4];
        private readonly FrameworkElement[] _stressViews = new FrameworkElement[4];
        private int _stressView;
        private const int StressViewTests = 0, StressViewBench = 1, StressViewMonitor = 2, StressViewSys = 3;

        private StressSettings StressCfg
        {
            get { return _stressSettings ?? (_stressSettings = StressSettings.Current); }
        }

        private void SaveStressCfg()
        {
            // The working copy stays the same object (the option controls hold it); a sanitized copy is saved.
            StressSettings.Save(StressCfg);
        }

        // ==================== Plan catalog ====================
        private struct PlanTile
        {
            public StressPlanKind Kind;
            public string Glyph;
            public PlanTile(StressPlanKind k, string g) { Kind = k; Glyph = g; }
        }

        private static string PlanGlyph(StressPlanKind k)
        {
            foreach (var g in StressCatalog) foreach (PlanTile t in g.Value) if (t.Kind == k) return t.Glyph;
            return "";
        }

        /// <summary>Sections of the catalog: localization key of the header, then its tests.</summary>
        private static readonly KeyValuePair<string, PlanTile[]>[] StressCatalog =
        {
            new KeyValuePair<string, PlanTile[]>("stress.group_suites", new[]
            {
                new PlanTile(StressPlanKind.Quick, ""), new PlanTile(StressPlanKind.Thorough, "")
            }),
            new KeyValuePair<string, PlanTile[]>("stress.group_certificates", new[]
            {
                new PlanTile(StressPlanKind.CertSystem, ""), new PlanTile(StressPlanKind.CertSystemNoGpu, ""),
                new PlanTile(StressPlanKind.CertCpu, ""), new PlanTile(StressPlanKind.CertMemory, ""), new PlanTile(StressPlanKind.CertGpu, "")
            }),
            new KeyValuePair<string, PlanTile[]>("stress.cat_cpu", new[]
            {
                new PlanTile(StressPlanKind.CpuAllCore, ""), new PlanTile(StressPlanKind.CpuPerCore, ""), new PlanTile(StressPlanKind.Linpack, "")
            }),
            new KeyValuePair<string, PlanTile[]>("stress.cat_memory", new[]
            {
                new PlanTile(StressPlanKind.Ram, ""), new PlanTile(StressPlanKind.CpuRam, "")
            }),
            new KeyValuePair<string, PlanTile[]>("stress.cat_gpu", new[]
            {
                new PlanTile(StressPlanKind.GpuCompute, ""), new PlanTile(StressPlanKind.Vram, ""),
                new PlanTile(StressPlanKind.Power, ""), new PlanTile(StressPlanKind.Transient, "")
            }),
            new KeyValuePair<string, PlanTile[]>("stress.cat_other", new[]
            {
                new PlanTile(StressPlanKind.Disk, ""), new PlanTile(StressPlanKind.Monitor, "")
            }),
            new KeyValuePair<string, PlanTile[]>("stress.group_custom", new[]
            {
                new PlanTile(StressPlanKind.Custom, "")
            })
        };

        // ==================== BUILD ====================
        private void BuildStressPage()
        {
            _pageStress = new Grid { Visibility = Visibility.Collapsed };
            _pageStress.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _pageStress.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _pageStress.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var hdr = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            _lblStressTitle = ResFg(new TextBlock { FontSize = 24, FontWeight = FontWeights.SemiBold, FontFamily = Ds.DisplayFont }, "TextPrimary");
            _lblStressSub = ResFg(new TextBlock { FontSize = 13, Margin = new Thickness(0, 2, 0, 0) }, "TextSecondary");
            hdr.Children.Add(_lblStressTitle);
            hdr.Children.Add(_lblStressSub);
            _pageStress.Children.Add(hdr);

            // Segmented control for the four views
            var seg = ResBorder(ResBg(new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(3), Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left }, "BgCard"), "BorderCard");
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            string[] glyphs = { "", "", "", "" };
            for (int i = 0; i < 4; i++)
            {
                int view = i;
                Button b = CreateFlatButton("", "BgCard", "TextSecondary", "BgCard", new Thickness(14, 6, 14, 6), 12.5);
                b.Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0);
                b.Click += (s, e) => SwitchStressView(view);
                b.Tag = glyphs[i];
                _stressTabBtns[i] = b;
                tabs.Children.Add(b);
            }
            seg.Child = tabs;
            Grid.SetRow(seg, 1);
            _pageStress.Children.Add(seg);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(262) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.Children.Add(BuildStressRail());
            var dash = BuildStressDashboard();
            Grid.SetColumn(dash, 2);
            body.Children.Add(dash);

            _stressViews[StressViewTests] = body;
            _stressViews[StressViewBench] = BuildBenchView();
            _stressViews[StressViewMonitor] = BuildMonitorView();
            _stressViews[StressViewSys] = BuildSysInfoView();
            for (int i = 0; i < 4; i++)
            {
                Grid.SetRow(_stressViews[i], 2);
                _stressViews[i].Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
                _pageStress.Children.Add(_stressViews[i]);
            }

            _pageStress.IsVisibleChanged += (s, e) => OnStressViewVisibility();
            Loaded += (s, e) => OnStressPageLoaded();
        }

        private void SwitchStressView(int view)
        {
            _stressView = view;
            for (int i = 0; i < 4; i++)
            {
                _stressViews[i].Visibility = i == view ? Visibility.Visible : Visibility.Collapsed;
                StyleSegment(_stressTabBtns[i], i == view);
            }
            OnStressViewVisibility();
        }

        /// <summary>Segmented-control button: filled accent when active, flat otherwise.</summary>
        private void StyleSegment(Button b, bool active)
        {
            b.SetResourceReference(Button.BackgroundProperty, active ? "Accent" : "BgCard");
            b.SetResourceReference(Button.ForegroundProperty, active ? "OnAccent" : "TextSecondary");
            b.SetResourceReference(Button.BorderBrushProperty, active ? "Accent" : "BgCard");
        }

        /// <summary>Starts / stops the live readers of the views that need them.</summary>
        private void OnStressViewVisibility()
        {
            bool shown = _pageStress != null && _pageStress.IsVisible;
            SetMonitorActive(shown && _stressView == StressViewMonitor);
            SetGaugesActive(shown && (_stressView == StressViewTests || _stressView == StressViewMonitor));
            if (shown && _stressView == StressViewSys) EnsureSysInfo();
            if (shown && _stressView == StressViewBench) RenderBenchResults();
        }

        private Border StressCard(Thickness margin, Thickness padding)
        {
            return ResBorder(ResBg(new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = padding,
                Margin = margin
            }, "BgCard"), "BorderCard");
        }

        /// <summary>Round icon badge (soft accent background, accent glyph).</summary>
        private Border IconBadge(string glyph, double size, double glyphSize, out TextBlock icon)
        {
            var b = ResBg(new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), VerticalAlignment = VerticalAlignment.Center }, "AccentSoftBg");
            icon = ResFg(Ds.Icon(glyph, glyphSize), "AccentText");
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            b.Child = icon;
            return b;
        }

        /// <summary>Small pill toggle used in panel headers (Chart / Results, Settings / Live).</summary>
        private Button PanelPill(Action click)
        {
            Button b = CreateFlatButton("", "BgSubtle", "TextSecondary", "BgSubtle", new Thickness(10, 3, 10, 3), 11.5);
            b.Margin = new Thickness(4, 0, 0, 0);
            b.Click += (s, e) => click();
            return b;
        }

        private void StylePill(Button b, bool active)
        {
            b.SetResourceReference(Button.BackgroundProperty, active ? "AccentSoftBg" : "BgSubtle");
            b.SetResourceReference(Button.ForegroundProperty, active ? "AccentText" : "TextSecondary");
            b.SetResourceReference(Button.BorderBrushProperty, active ? "AccentSoftBg" : "BgSubtle");
        }

        // ---------------- Left rail: the test catalog
        private UIElement BuildStressRail()
        {
            Border card = StressCard(new Thickness(0), new Thickness(8, 10, 6, 10));
            _stressRail = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
            System.Windows.Automation.AutomationProperties.SetName(_stressRail, "Tests");
            card.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _stressRail };
            return card;
        }

        private void FillStressRail()
        {
            _stressRail.Children.Clear();
            _stressTiles.Clear();
            bool first = true;
            foreach (var section in StressCatalog)
            {
                _stressRail.Children.Add(ResFg(new TextBlock
                {
                    Text = Localizer.S(section.Key),
                    FontSize = 11, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(8, first ? 2 : 14, 0, 4)
                }, "TextMuted"));
                first = false;
                foreach (PlanTile t in section.Value) _stressRail.Children.Add(BuildPlanTile(t));
            }
            HighlightStressTile();
        }

        private string PlanTileSub(StressPlanKind k)
        {
            if (StressPlanner.IsSuite(k))
                return "≈ " + FormatStressDuration(Math.Round(StressPlanner.Build(k, 10, StressCfg).TotalSec / 300.0) * 300)
                       + (k == StressPlanKind.Thorough ? Localizer.S("stress.overnight") : "");
            if (StressPlanner.IsCertificate(k))
                return FormatStressDuration(StressPlanner.CertMinutes(k, CertLevel.Bronze) * 60) + " – " + FormatStressDuration(StressPlanner.CertMinutes(k, CertLevel.Platinum) * 60);
            if (k == StressPlanKind.Custom)
                return Localizer.F("stress.tile_custom", StressCfg.Custom.Count);
            return null;
        }

        private UIElement BuildPlanTile(PlanTile t)
        {
            var tile = new ClickableCard
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 1, 0, 1)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock icon;
            Border badge = IconBadge(t.Glyph, 30, 15, out icon);
            g.Children.Add(badge);
            var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(ResFg(new TextBlock { Text = StressText.PlanName(t.Kind), FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, "TextPrimary"));
            string sub = PlanTileSub(t.Kind);
            if (!string.IsNullOrEmpty(sub))
                text.Children.Add(ResFg(new TextBlock { Text = sub, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis }, "TextMuted"));
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            tile.Child = g;
            tile.ToolTip = StressText.PlanName(t.Kind);
            StressPlanKind kind = t.Kind;
            tile.Activated += () =>
            {
                if (_stressRunner.IsRunning || _benchRunning) return;
                SelectStressPlan(kind);
                SetStressSide(false);
            };
            tile.MouseEnter += (s, e) => { if (kind != _stressPlan) tile.SetResourceReference(Border.BackgroundProperty, "BgSubtle"); };
            tile.MouseLeave += (s, e) => HighlightStressTile();
            _stressTiles[kind] = tile;
            return tile;
        }

        private void HighlightStressTile()
        {
            foreach (var kv in _stressTiles)
            {
                bool on = kv.Key == _stressPlan;
                kv.Value.SetResourceReference(Border.BackgroundProperty, on ? "AccentSoftBg" : "BgCard");
                kv.Value.SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "BgCard");
                kv.Value.Opacity = _stressRunner.IsRunning && !on ? 0.55 : 1;
            }
        }

        /// <summary>The selected test (true once a plan tile is selected in the catalog).</summary>
        private bool IsStressPlanShown(StressPlanKind k) { return _stressPlan == k && _stressTiles.ContainsKey(k); }

        private int StressPlanIndex(StressPlanKind k) { return _stressTiles.ContainsKey(k) ? (int)k : -1; }

        /// <summary>Selects a plan in the catalog and rebuilds its options and description.</summary>
        private void SelectStressPlan(StressPlanKind k)
        {
            _stressPlan = k;
            StressCfg.LastPlan = k;
            SaveStressCfg();
            HighlightStressTile();
            BuildStressOptions();
            UpdateStressPlanHint();
        }

        // ---------------- Right: the dashboard
        private Grid BuildStressDashboard()
        {
            var dash = new Grid();
            dash.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            dash.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            dash.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 240 });

            dash.Children.Add(BuildStressHero());

            var gauges = BuildGaugeRow(out _stressGauges);
            gauges.Margin = new Thickness(0, 12, 0, 12);
            Grid.SetRow(gauges, 1);
            dash.Children.Add(gauges);

            var main = new Grid();
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(318) });
            Grid.SetRow(main, 2);
            dash.Children.Add(main);

            // Chart / results
            var left = new Grid();
            _stressChartCard = StressCard(new Thickness(0), new Thickness(16, 12, 16, 12));
            var cg = new Grid();
            cg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _btnStressViewChart = PanelPill(() => SetStressMain(false));
            _btnStressViewResults = PanelPill(() => SetStressMain(true));
            cg.Children.Add(PanelHeader(out _lblStressLegend, _btnStressViewChart, _btnStressViewResults));
            _stressChart = new AreaChart { Capacity = 180, Margin = new Thickness(0, 8, 0, 0) };
            _stressChart.SetResourceReference(AreaChart.GridBrushProperty, "ChartGrid");
            Grid.SetRow(_stressChart, 1);
            cg.Children.Add(_stressChart);
            _stressChartCard.Child = cg;
            left.Children.Add(_stressChartCard);

            _stressResultsCard = StressCard(new Thickness(0), new Thickness(16, 12, 10, 12));
            _stressResultsCard.Visibility = Visibility.Collapsed;
            var rg = new Grid();
            rg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Button rChart = PanelPill(() => SetStressMain(false)), rRes = PanelPill(() => SetStressMain(true));
            TextBlock rTitle;
            rg.Children.Add(PanelHeader(out rTitle, rChart, rRes));
            rTitle.Tag = "results";
            _stressResultsPanel = new StackPanel { Margin = new Thickness(0, 4, 6, 0) };
            var rsv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _stressResultsPanel };
            Grid.SetRow(rsv, 1);
            rg.Children.Add(rsv);
            _stressResultsCard.Child = rg;
            _stressResultsCard.Tag = new object[] { rTitle, rChart, rRes };
            left.Children.Add(_stressResultsCard);
            main.Children.Add(left);

            // Settings / live
            Border side = StressCard(new Thickness(0), new Thickness(14, 12, 10, 12));
            var sg = new Grid();
            sg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            sg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _btnStressSideSettings = PanelPill(() => SetStressSide(false));
            _btnStressSideLive = PanelPill(() => SetStressSide(true));
            var sideHead = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            _btnStressSideSettings.Margin = new Thickness(0);
            sideHead.Children.Add(_btnStressSideSettings);
            sideHead.Children.Add(_btnStressSideLive);
            sg.Children.Add(sideHead);
            _stressSettingsPane = BuildStressSettingsPane();
            _stressLivePane = BuildStressLivePane();
            Grid.SetRow(_stressSettingsPane, 1);
            Grid.SetRow(_stressLivePane, 1);
            sg.Children.Add(_stressSettingsPane);
            sg.Children.Add(_stressLivePane);
            side.Child = sg;
            Grid.SetColumn(side, 2);
            main.Children.Add(side);
            SetStressSide(false);
            return dash;
        }

        private Grid PanelHeader(out TextBlock title, Button a, Button b)
        {
            var h = new Grid();
            h.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            h.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            title = ResFg(new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) }, "TextSecondary");
            h.Children.Add(title);
            var pills = new StackPanel { Orientation = Orientation.Horizontal };
            pills.Children.Add(a);
            pills.Children.Add(b);
            Grid.SetColumn(pills, 1);
            h.Children.Add(pills);
            return h;
        }

        private bool _stressShowResults, _stressShowLive;

        private void SetStressMain(bool results)
        {
            _stressShowResults = results && _stressShownRecord != null;
            _stressChartCard.Visibility = _stressShowResults ? Visibility.Collapsed : Visibility.Visible;
            _stressResultsCard.Visibility = _stressShowResults ? Visibility.Visible : Visibility.Collapsed;
            StylePill(_btnStressViewChart, !_stressShowResults);
            StylePill(_btnStressViewResults, _stressShowResults);
            var parts = _stressResultsCard.Tag as object[];
            if (parts != null) { StylePill((Button)parts[1], !_stressShowResults); StylePill((Button)parts[2], _stressShowResults); }
            _btnStressViewResults.IsEnabled = _stressShownRecord != null;
        }

        private void SetStressSide(bool live)
        {
            _stressShowLive = live;
            _stressSettingsPane.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
            _stressLivePane.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            StylePill(_btnStressSideSettings, !live);
            StylePill(_btnStressSideLive, live);
        }

        private UIElement BuildStressHero()
        {
            Border hero = StressCard(new Thickness(0), new Thickness(18, 14, 18, 14));
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border badge = IconBadge("", 52, 24, out _stressHeroIcon);
            badge.VerticalAlignment = VerticalAlignment.Top;
            g.Children.Add(badge);

            var text = new StackPanel { Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            _lblStressPhase = ResFg(new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, FontFamily = Ds.DisplayFont, TextTrimming = TextTrimming.CharacterEllipsis }, "TextPrimary");
            text.Children.Add(_lblStressPhase);
            _lblStressPlanHint = ResFg(new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxHeight = 52, TextTrimming = TextTrimming.WordEllipsis, Margin = new Thickness(0, 3, 0, 0), LineHeight = 17 }, "TextSecondary");
            text.Children.Add(_lblStressPlanHint);
            _lblStressStatus = ResFg(new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis }, "AccentText");
            text.Children.Add(_lblStressStatus);
            _stressSteps = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            text.Children.Add(_stressSteps);
            Grid.SetColumn(text, 1);
            g.Children.Add(text);

            // Progress ring
            var ring = new Grid { Width = 94, Height = 94, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            _stressRing = new ScoreRing { StrokeWidth = 7 };
            _stressRing.SetResourceReference(ScoreRing.TrackBrushProperty, "BgSubtle");
            _stressRing.SetResourceReference(ScoreRing.FillBrushProperty, "Accent");
            ring.Children.Add(_stressRing);
            var rt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            _lblStressPercent = ResFg(new TextBlock { FontSize = 17, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Text = "0 %" }, "TextPrimary");
            _lblStressTimer = ResFg(new TextBlock { FontSize = 10, FontFamily = Ds.MonoFont, HorizontalAlignment = HorizontalAlignment.Center }, "TextMuted");
            rt.Children.Add(_lblStressPercent);
            rt.Children.Add(_lblStressTimer);
            ring.Children.Add(rt);
            Grid.SetColumn(ring, 2);
            g.Children.Add(ring);

            var btns = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 150 };
            _btnStartStress = CreateFlatButton("", "Accent", "OnAccent", "Accent", new Thickness(14, 10, 14, 10), 13.5);
            _btnStartStress.Click += async (s, e) => await StartStressRun();
            btns.Children.Add(_btnStartStress);
            _btnStopStress = CreateFlatButton("", "BgSubtle", "TextPrimary", "BorderCard", new Thickness(12, 7, 12, 7), 12.5);
            _btnStopStress.Margin = new Thickness(0, 6, 0, 0);
            _btnStopStress.IsEnabled = false;
            _btnStopStress.Click += (s, e) =>
            {
                _stressRunner.RequestStop();
                _btnStopStress.IsEnabled = false;
                _lblStressStatus.Text = Localizer.S("main_window.stopping");
            };
            btns.Children.Add(_btnStopStress);
            _lblStressLast = ResFg(new TextBlock { FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), TextAlignment = TextAlignment.Center, MaxHeight = 30, TextTrimming = TextTrimming.CharacterEllipsis }, "TextMuted");
            btns.Children.Add(_lblStressLast);
            Grid.SetColumn(btns, 3);
            g.Children.Add(btns);
            hero.Child = g;
            return hero;
        }

        private FrameworkElement BuildStressSettingsPane()
        {
            var stack = new StackPanel { Margin = new Thickness(0, 10, 4, 0) };

            _stressDurationRow = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _lblStressDuration = ResFg(new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold }, "TextSecondary");
            _valStressDuration = ResFg(new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold }, "AccentText");
            Grid.SetColumn(_valStressDuration, 1);
            row.Children.Add(_lblStressDuration);
            row.Children.Add(_valStressDuration);
            _stressDurationRow.Children.Add(row);
            _slStressDuration = new Slider { Minimum = 1, Maximum = 120, Value = 10, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0, 6, 0, 0) };
            A11y.LabelFor(_slStressDuration, _lblStressDuration);
            _slStressDuration.ValueChanged += (s, e) => { UpdateStressDurationLabel(); UpdateStressPlanHint(); };
            _stressDurationRow.Children.Add(_slStressDuration);
            stack.Children.Add(_stressDurationRow);

            _stressOptPanel = new StackPanel();
            stack.Children.Add(_stressOptPanel);

            // Stages of certificates and custom schedules
            _stressStageList = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            stack.Children.Add(_stressStageList);

            _expStressSafety = StressExpander(BuildStressSafetyPanel());
            stack.Children.Add(_expStressSafety);

            var pc = new StackPanel();
            _lblStressCapsCaption = ResFg(new TextBlock(), "TextSecondary"); // header text of the expander
            _lblStressCaps = ResFg(new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 18 }, "TextMuted");
            pc.Children.Add(_lblStressCaps);
            _chkStressCpuTemp = new CheckBox { IsChecked = true, Margin = new Thickness(0, 10, 0, 0), FontSize = 12.5 };
            _chkStressCpuTemp.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            pc.Children.Add(_chkStressCpuTemp);
            _lblStressCpuTempHint = ResFg(new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 2, 0, 0), LineHeight = 16 }, "TextMuted");
            pc.Children.Add(_lblStressCpuTempHint);
            _expStressPc = StressExpander(pc);
            stack.Children.Add(_expStressPc);

            return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
        }

        private Expander StressExpander(UIElement content)
        {
            var e = new Expander { Content = content, Margin = new Thickness(0, 12, 0, 0), IsExpanded = false };
            e.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
            var inner = content as FrameworkElement;
            if (inner != null) inner.Margin = new Thickness(0, 6, 0, 0);
            return e;
        }

        private FrameworkElement BuildStressLivePane()
        {
            var g = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var tiles = new UniformGrid { Columns = 2, Rows = 2 };
            for (int i = 0; i < 4; i++)
            {
                var t = ResBg(new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(i % 2 == 0 ? 0 : 4, i < 2 ? 0 : 4, i % 2 == 0 ? 4 : 0, i < 2 ? 4 : 0) }, "BgSubtle");
                var st = new StackPanel();
                _stTileTitles[i] = ResFg(new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, "TextSecondary");
                _stTileVals[i] = ResFg(new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis }, "TextPrimary");
                _stTileSubs[i] = ResFg(new TextBlock { FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis }, "TextMuted");
                st.Children.Add(_stTileTitles[i]);
                st.Children.Add(_stTileVals[i]);
                st.Children.Add(_stTileSubs[i]);
                t.Child = st;
                tiles.Children.Add(t);
            }
            g.Children.Add(tiles);
            _txtStressLog = ResFg(ResBg(new TextBox
            {
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 10, 0, 0),
                FontSize = 11,
                FontFamily = Ds.MonoFont,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }, "BgSubtle"), "TextSecondary");
            System.Windows.Automation.AutomationProperties.SetName(_txtStressLog, "Log");
            Grid.SetRow(_txtStressLog, 1);
            g.Children.Add(_txtStressLog);
            return g;
        }

        // ==================== Live gauges ====================
        /// <summary>One gauge panel: arc, big value, unit, label and a detail line.</summary>
        private sealed class GaugeCard
        {
            public ArcGauge Arc;
            public TextBlock Value, Unit, Label, Sub;
        }

        private Grid BuildGaugeRow(out GaugeCard[] cards)
        {
            var row = new UniformGrid { Columns = 4, Rows = 1 };
            cards = new GaugeCard[4];
            for (int i = 0; i < 4; i++)
            {
                Border card = StressCard(new Thickness(i == 0 ? 0 : 6, 0, i == 3 ? 0 : 6, 0), new Thickness(12, 9, 12, 9));
                var st = new StackPanel();
                var gc = new GaugeCard();
                gc.Label = ResFg(new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, "TextSecondary");
                st.Children.Add(gc.Label);
                var arcHost = new Grid { Width = 112, Height = 74, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
                gc.Arc = new ArcGauge { StrokeWidth = 9 };
                gc.Arc.SetResourceReference(ArcGauge.TrackBrushProperty, "BgSubtle");
                gc.Arc.SetResourceReference(ArcGauge.StartBrushProperty, "ChartPower");
                gc.Arc.SetResourceReference(ArcGauge.EndBrushProperty, "ChartSeries4");
                gc.Arc.SetResourceReference(ArcGauge.AlertBrushProperty, "DangerFg");
                arcHost.Children.Add(gc.Arc);
                var val = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
                gc.Value = ResFg(new TextBlock { FontSize = 21, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Text = "—" }, "TextPrimary");
                gc.Unit = ResFg(new TextBlock { FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) }, "TextMuted");
                val.Children.Add(gc.Value);
                val.Children.Add(gc.Unit);
                arcHost.Children.Add(val);
                st.Children.Add(arcHost);
                gc.Sub = ResFg(new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) }, "TextMuted");
                st.Children.Add(gc.Sub);
                card.Child = st;
                row.Children.Add(card);
                cards[i] = gc;
            }
            var host = new Grid();
            host.Children.Add(row);
            return host;
        }

        private void SetGaugesActive(bool on)
        {
            SensorHub hub = SensorHub.Instance;
            if (on && _gaugeLease == null)
            {
                hub.Ticked += OnGaugeTick;
                _gaugeLease = hub.Acquire(false);
                UpdateGauges();
            }
            else if (!on && _gaugeLease != null)
            {
                hub.Ticked -= OnGaugeTick;
                _gaugeLease.Dispose();
                _gaugeLease = null;
            }
        }

        private void OnGaugeTick()
        {
            if (System.Threading.Interlocked.Exchange(ref _gaugePending, 1) == 1) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { UpdateGauges(); }
                catch (Exception ex) { Log.Warn(ex); }
                finally { System.Threading.Interlocked.Exchange(ref _gaugePending, 0); }
            }));
        }

        private void UpdateGauges()
        {
            SensorHub hub = SensorHub.Instance;
            SensorValue cpuT = hub.CpuTemp, cpuW = hub.CpuPower, cpuL = hub.CpuLoad, gpuT = hub.GpuTemp, gpuW = hub.GpuPower, gpuL = hub.GpuLoad, hot = hub.GpuHotSpot;
            StressSettings c = StressCfg;
            foreach (GaugeCard[] set in new[] { _stressGauges, _monitorGauges })
            {
                if (set == null) continue;
                if (cpuT != null) SetGauge(set[0], StressText.CpuTemp, cpuT.Value, "°C", c.CpuCritC, StressText.Max + " " + cpuT.Max.ToString("0") + " °C", cpuT.Value >= c.CpuCritC - 5);
                else if (cpuL != null) SetGauge(set[0], Localizer.S("stress.g_cpu_load"), cpuL.Value, "%", 100, Localizer.S("stress.g_need_full"), false);
                else SetGauge(set[0], StressText.CpuTemp, double.NaN, "°C", 100, Localizer.S("stress.g_need_full"), false);

                if (cpuW != null && cpuW.Max > 0) SetGauge(set[1], Localizer.S("stress.g_cpu_power"), cpuW.Value, "W", Math.Max(120, Math.Ceiling(cpuW.Max * 1.15 / 10) * 10), StressText.Max + " " + cpuW.Max.ToString("0") + " W", false);
                else SetGauge(set[1], Localizer.S("stress.g_cpu_power"), double.NaN, "W", 100, Localizer.S("stress.g_need_full"), false);

                if (gpuT != null)
                    SetGauge(set[2], StressText.GpuTemp, gpuT.Value, "°C", c.GpuCritC,
                        StressText.Max + " " + gpuT.Max.ToString("0") + " °C" + (hot != null ? " · hot spot " + hot.Value.ToString("0") + " °C" : ""), gpuT.Value >= c.GpuCritC - 5);
                else SetGauge(set[2], StressText.GpuTemp, double.NaN, "°C", 100, StressText.NotAvailable, false);

                if (gpuW != null) SetGauge(set[3], StressText.GpuPower, gpuW.Value, "W", Math.Max(200, Math.Ceiling(gpuW.Max * 1.15 / 50) * 50), StressText.Max + " " + gpuW.Max.ToString("0") + " W", false);
                else if (gpuL != null) SetGauge(set[3], Localizer.S("stress.g_gpu_load"), gpuL.Value, "%", 100, StressText.Max + " " + gpuL.Max.ToString("0") + " %", false);
                else SetGauge(set[3], StressText.GpuPower, double.NaN, "W", 100, StressText.NotAvailable, false);
            }
        }

        private static void SetGauge(GaugeCard g, string label, double value, string unit, double max, string sub, bool alert)
        {
            g.Label.Text = label;
            g.Value.Text = double.IsNaN(value) ? "—" : value.ToString(value < 10 && unit != "%" ? "0.0" : "0");
            g.Unit.Text = unit;
            g.Sub.Text = sub;
            g.Sub.ToolTip = sub;
            g.Arc.Maximum = max;
            g.Arc.Value = value;
            g.Arc.Alert = alert;
            g.Value.SetResourceReference(TextBlock.ForegroundProperty, alert ? "DangerFg" : "TextPrimary");
        }

        // ==================== LABELS ====================
        private void RefreshStressPageLabels()
        {
            _lblStressTitle.Text = Localizer.S("health.stability_test");
            _lblStressSub.Text = Localizer.S("stress.every_test_checks_its_own_results");
            _lblStressCapsCaption.Text = Localizer.S("stress.this_pc");
            _expStressPc.Header = Localizer.S("stress.this_pc");
            _expStressSafety.Header = Localizer.S("stress_opt.safety");
            _btnStartStress.Content = Localizer.S("stress.start");
            _btnStopStress.Content = Localizer.S("stress.stop");
            _btnStressViewChart.Content = Localizer.S("stress.view_chart");
            _btnStressViewResults.Content = Localizer.S("stress.view_results");
            var parts = _stressResultsCard.Tag as object[];
            if (parts != null)
            {
                ((Button)parts[1]).Content = Localizer.S("stress.view_chart");
                ((Button)parts[2]).Content = Localizer.S("stress.view_results");
                ((TextBlock)parts[0]).Text = Localizer.S("stress.view_results");
            }
            _btnStressSideSettings.Content = Localizer.S("stress.side_settings");
            _btnStressSideLive.Content = Localizer.S("stress.side_live");
            string[] tabs = { Localizer.S("stress.tab_tests"), Localizer.S("stress.tab_bench"), Localizer.S("stress.tab_monitor"), Localizer.S("stress.tab_sysinfo") };
            for (int i = 0; i < 4; i++)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                var ic = Ds.Icon((string)_stressTabBtns[i].Tag, 13);
                ic.Margin = new Thickness(0, 0, 7, 0);
                ic.VerticalAlignment = VerticalAlignment.Center;
                ic.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = _stressTabBtns[i] });
                content.Children.Add(ic);
                content.Children.Add(new TextBlock { Text = tabs[i], VerticalAlignment = VerticalAlignment.Center });
                _stressTabBtns[i].Content = content;
                System.Windows.Automation.AutomationProperties.SetName(_stressTabBtns[i], tabs[i]);
                StyleSegment(_stressTabBtns[i], i == _stressView);
            }

            if (_stressSettings == null) _stressPlan = StressCfg.LastPlan;
            FillStressRail();
            BuildStressOptions();
            RefreshStressSafetyLabels();
            UpdateStressPlanHint();
            RefreshStressCaps();
            RefreshStressLast();
            RefreshBenchLabels();
            RefreshMonitorLabels();
            RefreshSysInfoLabels();
            UpdateGauges();
            SetStressMain(_stressShowResults);
            SetStressSide(_stressShowLive);
            if (_lblStressLegend.Text.Length == 0) _lblStressLegend.Text = Localizer.S("stress.chart_waiting");
            if (!_stressRunner.IsRunning && _stressStageShown < 0)
            {
                _lblStressPhase.Text = StressText.PlanName(_stressPlan);
                _lblStressStatus.Text = "";
                ResetStressTiles();
            }
        }

        private void UpdateStressDurationLabel()
        {
            int v = (int)_slStressDuration.Value;
            _valStressDuration.Text = v >= 60 && _stressPlan == StressPlanKind.Monitor ? FormatStressDuration(v * 60) : v + " min";
        }

        private void UpdateStressPlanHint()
        {
            if (_lblStressPlanHint == null || _stressRail == null) return;
            bool fixedDur = StressPlanner.HasFixedDuration(_stressPlan);
            _stressDurationRow.Visibility = fixedDur ? Visibility.Collapsed : Visibility.Visible;
            if (_stressPlan == StressPlanKind.CpuPerCore)
            {
                _lblStressDuration.Text = Localizer.S("stress.time_per_core");
                _slStressDuration.Maximum = 30;
            }
            else
            {
                _lblStressDuration.Text = Localizer.S("stress.duration");
                _slStressDuration.Maximum = _stressPlan == StressPlanKind.Monitor ? 720 : 120;
            }
            UpdateStressDurationLabel();

            StressPlan plan = StressPlanner.Build(_stressPlan, (int)_slStressDuration.Value, StressCfg);
            string dur = FormatStressDuration(plan.TotalSec);
            string gb = StressText.Gb(plan.DiskBytes);
            string drive = StressPlanner.DriveOf(StressCfg.Options.DiskDrive);
            string t;
            switch (_stressPlan)
            {
                case StressPlanKind.Quick: t = Localizer.S("stress.runs_7_verified_tests_in_cpu"); drive = StressPlanner.TestDrive; break;
                case StressPlanKind.Thorough: t = Localizer.S("stress.the_same_7_tests_long_version"); drive = StressPlanner.TestDrive; break;
                case StressPlanKind.CpuAllCore: t = Localizer.F("stress.every_thread_loops_over_computations_who", CpuWork.SimdLabel); break;
                case StressPlanKind.CpuPerCore: t = Localizer.S("stress.tests_each_core_on_its_own"); break;
                case StressPlanKind.GpuCompute: t = Localizer.S("stress.loads_the_graphics_card_with_a"); break;
                case StressPlanKind.Vram: t = Localizer.S("stress.fills_about_80_of_video_memory"); break;
                case StressPlanKind.Transient: t = Localizer.S("stress.swings_cpu_and_gpu_together_from"); break;
                case StressPlanKind.Ram: t = Localizer.S("stress.tests_about_85_of_free_memory"); break;
                case StressPlanKind.Linpack: t = Localizer.S("stress.hint_linpack"); break;
                case StressPlanKind.CpuRam: t = Localizer.S("stress.hint_cpu_ram"); break;
                case StressPlanKind.Power: t = Localizer.S("stress.hint_power"); break;
                case StressPlanKind.Monitor: t = Localizer.S("stress.hint_monitor"); break;
                case StressPlanKind.Custom: t = plan.Stages.Count == 0 ? Localizer.S("stress.hint_custom_empty") : Localizer.S("stress.hint_custom"); break;
                case StressPlanKind.Disk: t = Localizer.S("stress.disk_plan_hint"); break;
                default: t = Localizer.S("stress.hint_certificate"); break;
            }
            // {0} duration, {1} size, {2} drive (each hint uses the ones it needs).
            string text = string.Format(t, dur, gb, drive);
            _lblStressPlanHint.Text = text;
            _lblStressPlanHint.ToolTip = text;
            if (_stressHeroIcon != null && !_stressRunner.IsRunning) _stressHeroIcon.Text = PlanGlyph(_stressPlan);
            if (!_stressRunner.IsRunning && _stressStageShown < 0) _lblStressPhase.Text = StressText.PlanTitle(_stressPlan, plan.Level.HasValue ? (int)plan.Level.Value : -1);

            bool list = StressPlanner.IsCertificate(_stressPlan) || _stressPlan == StressPlanKind.Custom || StressPlanner.IsSuite(_stressPlan);
            _stressStageList.Children.Clear();
            if (list && plan.Stages.Count > 0)
            {
                _stressStageList.Children.Add(OptCaption(Localizer.S("stress_report.stages") + " · " + dur, 8));
                for (int i = 0; i < plan.Stages.Count; i++) _stressStageList.Children.Add(StageListRow(i, plan.Stages[i]));
            }
            if (!_stressRunner.IsRunning && !_benchRunning) _btnStartStress.IsEnabled = plan.Stages.Count > 0;
            if (_stressPlan == StressPlanKind.Custom && _stressTiles.ContainsKey(StressPlanKind.Custom))
            {
                // Keep the tile's "N tests" in step with the editor.
                var g = _stressTiles[StressPlanKind.Custom].Child as Grid;
                var sp = g != null ? g.Children.OfType<StackPanel>().FirstOrDefault() : null;
                if (sp != null && sp.Children.Count > 1) ((TextBlock)sp.Children[1]).Text = PlanTileSub(StressPlanKind.Custom);
            }
        }

        /// <summary>One stage of a suite / certificate / schedule: icon, name, options, duration.</summary>
        private UIElement StageListRow(int index, StressStage s)
        {
            var row = ResBg(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 3, 0, 0) }, "BgSubtle");
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ic = ResFg(Ds.Icon(PlanGlyph(PlanOfStage(s.Kind)), 13), "AccentText");
            ic.VerticalAlignment = VerticalAlignment.Top;
            ic.Margin = new Thickness(0, 2, 0, 0);
            g.Children.Add(ic);
            var t = new StackPanel();
            t.Children.Add(ResFg(new TextBlock { Text = StressText.StageName(s.Kind), FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, "TextPrimary"));
            if (!string.IsNullOrEmpty(s.Variant))
                t.Children.Add(ResFg(new TextBlock { Text = Localizer.Render(s.Variant), FontSize = 11, TextWrapping = TextWrapping.Wrap }, "TextMuted"));
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            var d = ResFg(new TextBlock { Text = FormatStressDuration(s.DurationSec), FontSize = 11.5, FontFamily = Ds.MonoFont, Margin = new Thickness(8, 1, 0, 0) }, "TextSecondary");
            Grid.SetColumn(d, 2);
            g.Children.Add(d);
            row.Child = g;
            return row;
        }

        private static string FormatStressDuration(double sec) { return StressReport.FormatDuration(sec); }

        private static string Clock(double sec)
        {
            var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
            return ts.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)ts.TotalHours, ts.Minutes, ts.Seconds) : string.Format("{0:00}:{1:00}", ts.Minutes, ts.Seconds);
        }

        private void RefreshStressCaps()
        {
            var c = _stressCaps;
            if (c == null)
            {
                _lblStressCaps.Text = Localizer.S("stress.detecting_hardware");
                RefreshStressCpuTempOption();
                return;
            }
            var lines = new List<string>();
            lines.Add(string.Format(Localizer.S("stress.cpu_cores_threads"), c.Cores, c.Threads, c.Simd) + (string.IsNullOrEmpty(c.Hybrid) ? "" : " · " + c.Hybrid));
            lines.Add(Localizer.F("stress.caches_line", StressText.Size(c.L2Bytes), c.L3Bytes > 0 ? StressText.Size(c.L3Bytes) : "—"));
            if (!string.IsNullOrEmpty(c.GpuName))
                lines.Add(string.Format(Localizer.S("stress.graphics"), c.GpuName, StressText.Gb(c.GpuMemBytes))
                          + (c.GpuSensor != null ? Localizer.S("stress.sensors") + c.GpuSensor + ")"
                                                 : Localizer.S("stress.no_sensors")));
            else
                lines.Add(Localizer.S("stress.graphics_no_opencl_capable_gpu_gpu"));
            lines.Add(string.Format(Localizer.S("stress.free_memory_of"), StressText.Gb(c.RamAvailBytes), StressText.Gb(c.RamTotalBytes)));
            lines.Add(string.Format(Localizer.S("stress.test_drive_free"), c.Drive, StressText.Gb(c.DiskFreeBytes)));
            _lblStressCaps.Text = string.Join("\n", lines);
            RefreshStressCpuTempOption();
        }

        /// <summary>Driver-backed sensors need the signed PawnIO driver, plus admin rights (direct, or through one UAC prompt).</summary>
        private void RefreshStressCpuTempOption()
        {
            if (_chkStressCpuTemp == null) return;
            _chkStressCpuTemp.Content = Localizer.S("stress.full_sensors");
            var c = _stressCaps;
            bool pawn = c != null ? c.PawnIo : CpuTempReader.PawnIoInstalled;
            bool admin = c != null ? c.IsAdmin : Elevation.IsAdministrator();
            _chkStressCpuTemp.IsEnabled = pawn && !_stressRunner.IsRunning;
            if (!pawn)
            {
                _chkStressCpuTemp.IsChecked = false;
                _lblStressCpuTempHint.Text = Localizer.S("stress.needs_the_pawnio_driver_free_signed");
            }
            else if (admin)
                _lblStressCpuTempHint.Text = Localizer.S("stress.read_directly_through_pawnio_administrat");
            else
                _lblStressCpuTempHint.Text = Localizer.S("stress.read_through_pawnio_windows_will_ask");
        }

        private void RefreshStressLast()
        {
            var last = History.StressRuns().FirstOrDefault();
            if (last == null) { _lblStressLast.Text = Localizer.S("stress.no_test_run_yet"); return; }
            int ok = last.Stages.Count(s => s.Outcome == StressOutcome.Passed);
            _lblStressLast.Text = string.Format(Localizer.S("stress.last_test_0_g_passed"),
                last.Time.ToString("g", Localizer.Culture), StressText.PlanTitle(last.Plan, last.Level), ok, last.Stages.Count);
            _lblStressLast.ToolTip = _lblStressLast.Text;
        }

        private void ResetStressTiles()
        {
            string[] titles =
            {
                Localizer.S("stress.clock"),
                Localizer.S("stress.load"),
                StressText.Verified,
                StressText.Errors
            };
            for (int i = 0; i < 4; i++)
            {
                _stTileTitles[i].Text = titles[i];
                _stTileTitles[i].ToolTip = titles[i];
                _stTileVals[i].Text = "—";
                _stTileVals[i].SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                _stTileSubs[i].Text = "";
            }
            _stressRing.Value = 0;
            _lblStressPercent.Text = "0 %";
            _lblStressTimer.Text = "";
        }

        // ==================== STARTUP ====================
        private void OnStressPageLoaded()
        {
            // A test that was running when the PC went down leaves its marker behind.
            StressRunRecord rec = null;
            try { rec = StressRunner.RecoverInterrupted(); } catch (Exception ex) { Log.Warn(ex); }
            if (rec != null)
            {
                RenderStressResults(rec, true);
                RefreshStressLast();
                var bad = rec.Stages.LastOrDefault();
                if (bad != null && bad.Outcome == StressOutcome.Interrupted)
                    SetToast(string.Format(Localizer.S("stress.the_last_stability_test_did_not"), StressText.StageName(bad.Kind)), "DangerFg");
            }
            else
            {
                var last = History.StressRuns().FirstOrDefault();
                if (last != null) RenderStressResults(last, true);
            }

            Task.Run(() => StressRunner.Probe()).ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion) { _stressCaps = t.Result; RefreshStressCaps(); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ==================== RUN ====================
        /// <summary>Screenshot harness only: a short real run (CPU, 1 GB of RAM, GPU) without the confirmation dialog.</summary>
        public Task RunStressDemoForCapture()
        {
            RamStress.MaxTestBytes = 1L << 30;
            return StartStressRun(new StressPlan
            {
                Kind = StressPlanKind.Quick,
                Stages = new List<StressStage>
                {
                    new StressStage { Kind = StressStageKind.CpuAllCore, DurationSec = 6 },
                    new StressStage { Kind = StressStageKind.Ram, DurationSec = 6 },
                    new StressStage { Kind = StressStageKind.GpuCompute, DurationSec = 6 }
                }
            });
        }

        /// <summary>Screenshot harness: shows one view of the page (0 tests, 1 benchmarks, 2 monitoring, 3 system).</summary>
        public void ShowStressViewForCapture(int view) { SwitchStressView(view); }

        /// <summary>Screenshot harness: the Tests view with a plan selected (never saved: settings are read-only there).</summary>
        public void SelectStressPlanForCapture(StressPlanKind k) { SwitchStressView(StressViewTests); SelectStressPlan(k); SetStressSide(false); }

        private async Task StartStressRun(StressPlan forced = null)
        {
            if (_stressRunner.IsRunning || _benchRunning) return;
            StressPlan plan = forced ?? StressPlanner.Build(_stressPlan, (int)_slStressDuration.Value, StressCfg);
            if (plan.Stages.Count == 0) return;
            // Read before the controls are locked for the run (locking disables the checkbox).
            bool fullSensors = _chkStressCpuTemp.IsEnabled && _chkStressCpuTemp.IsChecked == true;

            string diskLine = plan.DiskBytes > 0
                ? string.Format(Localizer.S("stress.and_about_will_be_written_then"), StressText.Gb(plan.DiskBytes),
                                StressPlanner.DriveOf(plan.Stages.First(s => s.Kind == StressStageKind.Disk).Options.DiskDrive))
                : "";
            string msg = string.Format(Localizer.S("stress.expected_duration_the_pc_will_be"),
                StressText.PlanTitle(plan.Kind, plan.Level.HasValue ? (int)plan.Level.Value : -1), FormatStressDuration(plan.TotalSec), diskLine);
            if (forced == null && MessageBox.Show(this, msg, "Dump Finder", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;

            _stressSeries.Clear();
            _stressStageShown = -1;
            _stressLastLogSec = -100;
            _stressErrorSoundPlayed = false;
            _txtStressLog.Clear();
            ResetStressTiles();
            _stressChart.Series.Clear();
            _stressChart.Refresh();
            SetStressMain(false);
            SetStressSide(true);
            BuildStressSteps(plan, -1, null);
            SetStressControlsEnabled(false);
            _lblStressPhase.Text = StressText.PlanTitle(plan.Kind, plan.Level.HasValue ? (int)plan.Level.Value : -1);
            _lblStressStatus.Text = StressText.Calibrating;
            AppendStressLog(string.Format("[{0:HH:mm:ss}] {1} · {2}", DateTime.Now, _lblStressPhase.Text, FormatStressDuration(plan.TotalSec)));
            if (forced == null && StressCfg.AutoMonitor) SwitchStressView(StressViewMonitor);

            StressRunRecord rec = null;
            try
            {
                rec = await _stressRunner.RunAsync(plan, s => Dispatcher.BeginInvoke(new Action(() => OnStressSample(plan, s))), fullSensors, StressCfg);
            }
            catch (Exception ex) { Log.Warn(ex); }

            SetStressControlsEnabled(true);
            RefreshStressCpuTempOption();
            _stressStageShown = -1;
            if (rec == null) return;

            BuildStressSteps(plan, -1, rec);
            if (rec.Completed) { _stressRing.Value = 100; _lblStressPercent.Text = "100 %"; }
            RenderStressResults(rec, false);
            RefreshStressLast();
            string verdict = StressVerdict(rec);
            _lblStressPhase.Text = verdict;
            _lblStressStatus.Text = "";
            AppendStressLog(string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, verdict));
            SetToast(verdict, rec.AnyFailure ? "DangerFg" : (rec.Stages.Any(s => s.Outcome == StressOutcome.Warning) || !rec.Completed ? "WarnFg" : "SuccessFg"));
            if (forced == null && StressCfg.Sound)
            {
                try { (rec.AnyFailure ? System.Media.SystemSounds.Hand : System.Media.SystemSounds.Asterisk).Play(); } catch { }
            }
            if (forced == null && _stressView == StressViewMonitor && StressCfg.AutoMonitor) SwitchStressView(StressViewTests);
        }

        private void SetStressControlsEnabled(bool on)
        {
            _btnStartStress.IsEnabled = on;
            _btnStopStress.IsEnabled = !on;
            _slStressDuration.IsEnabled = on;
            if (!on) _chkStressCpuTemp.IsEnabled = false;
            _stressOptPanel.IsEnabled = on;
            if (_stressSafetyPanel != null) _stressSafetyPanel.IsEnabled = on;
            if (_btnBenchRun != null) _btnBenchRun.IsEnabled = on && !_benchRunning;
            HighlightStressTile();
            if (on) UpdateStressPlanHint();
        }

        private void OnStressSample(StressPlan plan, StressSample s)
        {
            if (s.LogLine != null)
            {
                AppendStressLog(string.Format("[{0:HH:mm:ss}] {1}{2}", DateTime.Now, s.LogIsError ? "⚠ " : "", s.LogLine));
                if (s.LogIsError && !_stressErrorSoundPlayed && StressCfg.Sound)
                {
                    _stressErrorSoundPlayed = true;
                    try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
                }
                if (s.Tiles == null) return;
            }
            if (s.StageIndex != _stressStageShown)
            {
                _stressStageShown = s.StageIndex;
                _stressSeries.Clear();
                BuildStressSteps(plan, s.StageIndex, null);
                StressStage st = s.StageIndex >= 0 && s.StageIndex < plan.Stages.Count ? plan.Stages[s.StageIndex] : null;
                if (st != null)
                {
                    _stressHeroIcon.Text = PlanGlyph(PlanOfStage(st.Kind));
                    _lblStressPlanHint.Text = string.IsNullOrEmpty(st.Variant) ? "" : Localizer.Render(st.Variant);
                }
                AppendStressLog(string.Format("[{0:HH:mm:ss}] ▶ {1}{2}", DateTime.Now, s.StageName,
                    st != null && !string.IsNullOrEmpty(st.Variant) ? " (" + Localizer.Render(st.Variant) + ")" : ""));
            }
            if (s.Tiles == null) return;

            _lblStressPhase.Text = s.StageCount > 1
                ? string.Format(Localizer.S("stress.stage"), s.StageIndex + 1, s.StageCount, s.StageName)
                : s.StageName;
            _lblStressStatus.Text = s.Status ?? "";
            _lblStressStatus.ToolTip = s.Status;
            double pct = Math.Min(100, s.RunElapsedSec * 100.0 / Math.Max(1, s.RunTotalSec));
            _stressRing.Value = pct;
            _lblStressPercent.Text = ((int)pct) + " %";
            _lblStressTimer.Text = Clock(s.RunElapsedSec) + " / " + Clock(s.RunTotalSec);

            for (int i = 0; i < 4 && i < s.Tiles.Length; i++)
            {
                StressTile t = s.Tiles[i];
                if (_stTileTitles[i].Text != t.Title) { _stTileTitles[i].Text = t.Title; _stTileTitles[i].ToolTip = t.Title; }
                _stTileVals[i].Text = t.Value;
                _stTileSubs[i].Text = t.Sub ?? "";
                _stTileSubs[i].ToolTip = t.Sub;
                _stTileVals[i].SetResourceReference(TextBlock.ForegroundProperty, t.Tone == 2 ? "DangerFg" : (t.Tone == 1 ? "SuccessFg" : "TextPrimary"));
            }
            if (!string.IsNullOrEmpty(s.Legend)) _lblStressLegend.Text = s.Legend;
            if (!double.IsNaN(s.Series1) || !double.IsNaN(s.Series2))
            {
                _stressSeries.Add(s);
                if (_stressSeries.Count > 300) _stressSeries.RemoveAt(0);
                RedrawStressChart();
            }

            int sec = (int)s.RunElapsedSec;
            if (sec - _stressLastLogSec >= 15)
            {
                _stressLastLogSec = sec;
                AppendStressLog(string.Format("[+{0}] {1} | {2}", Clock(s.RunElapsedSec), s.Status,
                    string.Join(" | ", s.Tiles.Select(t => t.Title + " " + t.Value))));
            }
        }

        /// <summary>The catalog entry whose icon represents a stage.</summary>
        private static StressPlanKind PlanOfStage(StressStageKind k)
        {
            switch (k)
            {
                case StressStageKind.CpuPerCore: return StressPlanKind.CpuPerCore;
                case StressStageKind.GpuCompute: return StressPlanKind.GpuCompute;
                case StressStageKind.Vram: return StressPlanKind.Vram;
                case StressStageKind.Transient: return StressPlanKind.Transient;
                case StressStageKind.Ram: return StressPlanKind.Ram;
                case StressStageKind.Disk: return StressPlanKind.Disk;
                case StressStageKind.Linpack: return StressPlanKind.Linpack;
                case StressStageKind.CpuRam: return StressPlanKind.CpuRam;
                case StressStageKind.Power: return StressPlanKind.Power;
                case StressStageKind.Monitor: return StressPlanKind.Monitor;
                default: return StressPlanKind.CpuAllCore;
            }
        }

        private void AppendStressLog(string line)
        {
            _txtStressLog.AppendText(line + Environment.NewLine);
            if (_txtStressLog.LineCount > 3000) _txtStressLog.Text = string.Join(Environment.NewLine, _txtStressLog.Text.Split('\n').Skip(1000));
            _txtStressLog.ScrollToEnd();
        }

        // ==================== STEPS / RESULTS ====================
        private void BuildStressSteps(StressPlan plan, int current, StressRunRecord rec)
        {
            _stressSteps.Children.Clear();
            if (plan.Stages.Count < 2) return;
            for (int i = 0; i < plan.Stages.Count; i++)
            {
                string bg = "BgSubtle", fg = "TextMuted";
                if (rec != null && i < rec.Stages.Count)
                    OutcomeColors(rec.Stages[i].Outcome, out fg, out bg);
                else if (i == current) { bg = "Accent"; fg = "OnAccent"; }
                else if (i < current) { bg = "AccentSoftBg"; fg = "AccentText"; }
                var chip = ResBg(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 3, 4, 0) }, bg);
                var ic = ResFg(Ds.Icon(PlanGlyph(PlanOfStage(plan.Stages[i].Kind)), 12), fg);
                chip.Child = ic;
                chip.ToolTip = (i + 1) + ". " + StressText.StageName(plan.Stages[i].Kind)
                               + (string.IsNullOrEmpty(plan.Stages[i].Variant) ? "" : " — " + Localizer.Render(plan.Stages[i].Variant));
                _stressSteps.Children.Add(chip);
            }
        }

        private static void OutcomeColors(StressOutcome o, out string fg, out string bg)
        {
            switch (o)
            {
                case StressOutcome.Passed: fg = "SuccessFg"; bg = "SuccessSoftBg"; break;
                case StressOutcome.Warning: fg = "WarnFg"; bg = "WarnSoftBg"; break;
                case StressOutcome.Failed:
                case StressOutcome.Interrupted: fg = "DangerFg"; bg = "DangerSoftBg"; break;
                default: fg = "TextMuted"; bg = "BgSubtle"; break;
            }
        }

        private static string OutcomeGlyph(StressOutcome o)
        {
            switch (o)
            {
                case StressOutcome.Passed: return Glyph.Completed;
                case StressOutcome.Warning: return Glyph.Warning;
                case StressOutcome.Failed:
                case StressOutcome.Interrupted: return Glyph.ErrorBadge;
                default: return Glyph.Info;
            }
        }

        private static string OutcomeLabel(StressOutcome o) { return StressReport.OutcomeLabel(o); }

        private static string StressVerdict(StressRunRecord rec)
        {
            if (rec.AnyFailure)
                return Localizer.S("stress.instability_found_see_the_stages_in");
            if (!rec.Completed)
                return Localizer.S("stress.test_stopped_early_no_errors_up");
            if (rec.Level >= 0 && rec.Certified)
                return Localizer.F("stress.certificate_granted", StressText.PlanTitle(rec.Plan, rec.Level));
            if (rec.Stages.Any(s => s.Outcome == StressOutcome.Warning))
                return Localizer.S("stress.finished_with_points_to_watch");
            return Localizer.S("stress.no_errors_found");
        }

        private StressRunRecord _stressShownRecord;
        private bool _stressShownPrevious;

        private void RefreshStressResultsIfShown()
        {
            if (_stressShownRecord != null && _stressResultsPanel != null && !_stressRunner.IsRunning)
                Dispatcher.BeginInvoke(new Action(() => RenderStressResults(_stressShownRecord, _stressShownPrevious)));
        }

        private void RenderStressResults(StressRunRecord rec, bool previous)
        {
            _stressShownRecord = rec;
            _stressShownPrevious = previous;
            _stressResultsPanel.Children.Clear();

            // Verdict banner
            string fgKey, bgKey;
            OutcomeColors(rec.AnyFailure ? StressOutcome.Failed : (rec.Stages.Any(s => s.Outcome == StressOutcome.Warning) || !rec.Completed ? StressOutcome.Warning : StressOutcome.Passed), out fgKey, out bgKey);
            var banner = ResBg(new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 6) }, bgKey);
            var bg = new Grid();
            bg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var bIcon = ResFg(Ds.Icon(rec.Level >= 0 && rec.Certified ? "" : OutcomeGlyph(rec.AnyFailure ? StressOutcome.Failed : StressOutcome.Passed), 26), fgKey);
            bIcon.VerticalAlignment = VerticalAlignment.Center;
            bg.Children.Add(bIcon);
            var head = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
            head.Children.Add(ResFg(new TextBlock { Text = StressVerdict(rec), FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, fgKey));
            int passed = rec.Stages.Count(s => s.Outcome == StressOutcome.Passed);
            head.Children.Add(ResFg(new TextBlock
            {
                Text = (previous ? Localizer.S("stress.last_test") + " · " : "")
                       + StressText.PlanTitle(rec.Plan, rec.Level) + " · " + rec.Time.ToString("g", Localizer.Culture)
                       + " · " + Localizer.F("stress_report.summary_line", passed, rec.Stages.Count, FormatStressDuration(rec.Stages.Sum(s => s.DurationSec))),
                FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            }, "TextSecondary"));
            Grid.SetColumn(head, 1);
            bg.Children.Add(head);
            banner.Child = bg;
            _stressResultsPanel.Children.Add(banner);

            if (!rec.AnyFailure && rec.Completed && rec.Plan == StressPlanKind.Quick)
                _stressResultsPanel.Children.Add(ResFg(new TextBlock
                {
                    Text = Localizer.S("stress.a_passed_quick_test_is_a"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 2, 0, 4)
                }, "TextSecondary"));

            var actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
            Button report = CreateFlatButton(rec.Level >= 0 && rec.Certified ? Localizer.S("stress.export_certificate") : Localizer.S("stress.export_report"),
                                             "BgSubtle", "AccentText", "BorderCard", new Thickness(10, 5, 10, 5), 12);
            report.Margin = new Thickness(0, 0, 6, 4);
            report.Click += (s, e) => ExportStressReport(rec);
            actions.Children.Add(report);
            if (!string.IsNullOrEmpty(rec.SensorLog) && System.IO.File.Exists(rec.SensorLog))
            {
                Button csv = CreateFlatButton(Localizer.S("stress.open_sensor_log"), "BgSubtle", "AccentText", "BorderCard", new Thickness(10, 5, 10, 5), 12);
                csv.Margin = new Thickness(0, 0, 6, 4);
                string path = rec.SensorLog;
                csv.Click += (s, e) => { try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch (Exception ex) { Log.Warn(ex); } };
                actions.Children.Add(csv);
            }
            _stressResultsPanel.Children.Add(actions);

            foreach (StressStageResult r in rec.Stages)
                _stressResultsPanel.Children.Add(BuildStressResultRow(r));
            SetStressMain(true);
        }

        private void ExportStressReport(StressRunRecord rec)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "HTML (*.html)|*.html",
                FileName = "DumpFinder_" + (rec.Level >= 0 ? "certificate" : "stability") + "_" + rec.Time.ToString("yyyyMMdd_HHmm") + ".html"
            };
            if (dlg.ShowDialog(this) != true) return;
            string path = dlg.FileName;
            string verdict = StressVerdict(rec);
            Task.Run(() =>
            {
                List<SysInfoSection> sys = _sysInfo ?? SysInfo.Collect();
                System.IO.File.WriteAllText(path, StressReport.Html(rec, sys, verdict), new System.Text.UTF8Encoding(false));
            }).ContinueWith(t =>
            {
                if (t.Exception != null) { Log.Warn(t.Exception); SetToast(Localizer.S("stress.report_failed"), "DangerFg"); return; }
                SetToast(Localizer.S("stress.report_saved"), "SuccessFg");
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { Log.Warn(ex); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>One stage of the results: a card with its icon, outcome, summary, sensor peaks, advice and fixes.</summary>
        private UIElement BuildStressResultRow(StressStageResult r)
        {
            string fg, bg;
            OutcomeColors(r.Outcome, out fg, out bg);
            var card = ResBorder(ResBg(new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 6, 0, 0) }, "BgSubtle"), "BorderCard");
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var badge = ResBg(new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left }, bg);
            var icon = ResFg(Ds.Icon(PlanGlyph(PlanOfStage(r.Kind)), 15), fg);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            badge.Child = icon;
            row.Children.Add(badge);

            var col = new StackPanel();
            Grid.SetColumn(col, 1);
            var titleRow = new Grid();
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
            var name = new System.Windows.Documents.Run(StressText.StageName(r.Kind)) /* always in the display language */ { FontWeight = FontWeights.SemiBold };
            name.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextPrimary");
            title.Inlines.Add(name);
            if (!string.IsNullOrEmpty(r.Variant))
            {
                var variant = new System.Windows.Documents.Run("  " + Localizer.Render(r.Variant));
                variant.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextMuted");
                title.Inlines.Add(variant);
            }
            titleRow.Children.Add(title);
            var pill = ResBg(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 0, 0, 0) }, bg);
            pill.Child = ResFg(new TextBlock { Text = OutcomeLabel(r.Outcome) + (r.DurationSec > 0 ? " · " + FormatStressDuration(r.DurationSec) : ""), FontSize = 11, FontWeight = FontWeights.SemiBold }, fg);
            Grid.SetColumn(pill, 1);
            titleRow.Children.Add(pill);
            col.Children.Add(titleRow);
            if (!string.IsNullOrEmpty(r.Summary))
                col.Children.Add(ResFg(new TextBlock { Text = Localizer.Render(r.Summary), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) }, "TextSecondary"));
            if (r.Peaks != null && r.Peaks.Count > 0)
            {
                var peaks = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
                foreach (string p in r.Peaks)
                {
                    var chip = ResBg(new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 4, 4) }, "BgCard");
                    chip.Child = ResFg(new TextBlock { Text = Localizer.Render(p), FontSize = 11, FontFamily = Ds.MonoFont }, "TextSecondary");
                    peaks.Children.Add(chip);
                }
                col.Children.Add(peaks);
            }
            if (r.LastSensors != null && r.LastSensors.Count > 0)
            {
                var box = ResBg(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(0, 6, 0, 0) }, "BgCard");
                box.Child = ResFg(new TextBlock { Text = string.Join("\n", r.LastSensors.Select(p => Localizer.Render(p))), FontSize = 12, TextWrapping = TextWrapping.Wrap, FontFamily = Ds.MonoFont }, "TextPrimary");
                col.Children.Add(box);
            }
            if (!string.IsNullOrEmpty(r.Advice))
            {
                var box = ResBg(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(0, 6, 0, 0) }, bg);
                box.Child = ResFg(new TextBlock { Text = Localizer.Render(r.Advice), FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 17 }, "TextPrimary");
                col.Children.Add(box);
            }
            if (r.FixIds != null && r.FixIds.Count > 0)
            {
                var fixes = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                foreach (string id in r.FixIds)
                {
                    var fix = _lastResult != null && _lastResult.Fixes != null ? _lastResult.Fixes.FirstOrDefault(f => f.Id == id) : null;
                    var b = CreateFlatButton(Localizer.S("stress.fix") + (fix != null ? fix.Title : id),
                                             "BgCard", "AccentText", "BorderCard", new Thickness(10, 5, 10, 5), 12);
                    b.Margin = new Thickness(0, 0, 6, 4);
                    string fixId = id;
                    b.Click += (s, e) => OpenFix(fixId);
                    fixes.Children.Add(b);
                }
                col.Children.Add(fixes);
            }
            row.Children.Add(col);
            card.Child = row;
            return card;
        }

        // ==================== CHART ====================
        private void RedrawStressChart()
        {
            if (_stressChart == null) return;
            _stressChart.Series.Clear();
            _stressChart.Series.Add(new ChartSeries { Values = _stressSeries.Select(s => s.Series1).ToList(), Brush = GetBrush("ChartPower") });
            _stressChart.Series.Add(new ChartSeries { Values = _stressSeries.Select(s => s.Series2).ToList(), Brush = GetBrush("ChartTemp") });
            _stressChart.Refresh();
            if (_monitorChart != null) RedrawMonitorChart();
        }
    }
}
