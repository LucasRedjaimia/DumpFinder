using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using WinCrashDoctor.Stress;

namespace WinCrashDoctor
{
    /// <summary>Stability test › System information (CPU, memory modules, board / BIOS, graphics, drives, Windows).</summary>
    public partial class MainWindow
    {
        private List<SysInfoSection> _sysInfo;
        private bool _sysInfoLoading;
        private StackPanel _sysColLeft, _sysColRight;
        private Button _btnSysRefresh, _btnSysCopy;
        private TextBlock _lblSysStatus;

        private FrameworkElement BuildSysInfoView()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            _btnSysRefresh = CreateFlatButton("", "BgSubtle", "TextPrimary", "BorderCard", new Thickness(10, 5, 10, 5), 12);
            _btnSysRefresh.Margin = new Thickness(0, 0, 8, 0);
            _btnSysRefresh.Click += (s, e) => { _sysInfo = null; EnsureSysInfo(); };
            bar.Children.Add(_btnSysRefresh);
            _btnSysCopy = CreateFlatButton("", "BgSubtle", "AccentText", "BorderCard", new Thickness(10, 5, 10, 5), 12);
            _btnSysCopy.Margin = new Thickness(0, 0, 12, 0);
            _btnSysCopy.Click += (s, e) =>
            {
                if (_sysInfo == null) return;
                try { Clipboard.SetText(SysInfo.ToText(_sysInfo)); SetToast(Localizer.S("sysinfo.copied"), "SuccessFg"); }
                catch (Exception ex) { Log.Warn(ex); }
            };
            bar.Children.Add(_btnSysCopy);
            _lblSysStatus = ResFg(new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, "TextMuted");
            bar.Children.Add(_lblSysStatus);
            root.Children.Add(bar);

            var cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _sysColLeft = new StackPanel();
            _sysColRight = new StackPanel();
            Grid.SetColumn(_sysColRight, 2);
            cols.Children.Add(_sysColLeft);
            cols.Children.Add(_sysColRight);
            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = cols };
            Grid.SetRow(sv, 1);
            root.Children.Add(sv);
            return root;
        }

        private void RefreshSysInfoLabels()
        {
            if (_btnSysRefresh == null) return;
            _btnSysRefresh.Content = Localizer.S("sysinfo.refresh");
            _btnSysCopy.Content = Localizer.S("sysinfo.copy");
            // Labels are collected in the display language: read again after a language change.
            if (_sysInfo != null) { _sysInfo = null; if (_stressView == StressViewSys && _pageStress.IsVisible) EnsureSysInfo(); }
        }

        private void EnsureSysInfo()
        {
            if (_sysInfo != null) { RenderSysInfo(); return; }
            if (_sysInfoLoading) return;
            _sysInfoLoading = true;
            _lblSysStatus.Text = Localizer.S("sysinfo.reading");
            Task.Run(() => SysInfo.Collect()).ContinueWith(t =>
            {
                _sysInfoLoading = false;
                _sysInfo = t.Status == TaskStatus.RanToCompletion ? t.Result : new List<SysInfoSection>();
                _lblSysStatus.Text = "";
                RenderSysInfo();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void RenderSysInfo()
        {
            _sysColLeft.Children.Clear();
            _sysColRight.Children.Clear();
            if (_sysInfo == null) return;
            for (int i = 0; i < _sysInfo.Count; i++)
            {
                SysInfoSection s = _sysInfo[i];
                Border card = StressCard(new Thickness(0, 0, 0, 12), new Thickness(16, 12, 16, 12));
                var st = new StackPanel();
                st.Children.Add(ResFg(new TextBlock { Text = s.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) }, "TextPrimary"));
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.42, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                int r = 0;
                foreach (var kv in s.Rows)
                {
                    g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var k = ResFg(new TextBlock { Text = kv.Key, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 10, 3) }, "TextSecondary");
                    var v = ResFg(new TextBlock { Text = kv.Value, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) }, "TextPrimary");
                    Grid.SetRow(k, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1);
                    g.Children.Add(k); g.Children.Add(v);
                    r++;
                }
                st.Children.Add(g);
                card.Child = st;
                (i % 2 == 0 ? _sysColLeft : _sysColRight).Children.Add(card);
            }
        }
    }
}
