using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace WinCrashDoctor
{
    /// <summary>
    /// 240° arc gauge (open at the bottom) with rounded caps; the filled part is a gradient from
    /// <see cref="StartBrush"/> to <see cref="EndBrush"/>, or <see cref="AlertBrush"/> when <see cref="Alert"/> is set.
    /// </summary>
    public class ArcGauge : FrameworkElement
    {
        private static DependencyProperty Reg(string name, Type t, object def)
        {
            return DependencyProperty.Register(name, t, typeof(ArcGauge), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));
        }

        public static readonly DependencyProperty ValueProperty = Reg("Value", typeof(double), double.NaN);
        public static readonly DependencyProperty MaximumProperty = Reg("Maximum", typeof(double), 100.0);
        public static readonly DependencyProperty StrokeWidthProperty = Reg("StrokeWidth", typeof(double), 10.0);
        public static readonly DependencyProperty TrackBrushProperty = Reg("TrackBrush", typeof(Brush), Brushes.Gray);
        public static readonly DependencyProperty StartBrushProperty = Reg("StartBrush", typeof(Brush), Brushes.SlateBlue);
        public static readonly DependencyProperty EndBrushProperty = Reg("EndBrush", typeof(Brush), Brushes.Coral);
        public static readonly DependencyProperty AlertBrushProperty = Reg("AlertBrush", typeof(Brush), Brushes.Red);
        public static readonly DependencyProperty AlertProperty = Reg("Alert", typeof(bool), false);

        public double Value { get { return (double)GetValue(ValueProperty); } set { SetValue(ValueProperty, value); } }
        public double Maximum { get { return (double)GetValue(MaximumProperty); } set { SetValue(MaximumProperty, value); } }
        public double StrokeWidth { get { return (double)GetValue(StrokeWidthProperty); } set { SetValue(StrokeWidthProperty, value); } }
        public Brush TrackBrush { get { return (Brush)GetValue(TrackBrushProperty); } set { SetValue(TrackBrushProperty, value); } }
        public Brush StartBrush { get { return (Brush)GetValue(StartBrushProperty); } set { SetValue(StartBrushProperty, value); } }
        public Brush EndBrush { get { return (Brush)GetValue(EndBrushProperty); } set { SetValue(EndBrushProperty, value); } }
        public Brush AlertBrush { get { return (Brush)GetValue(AlertBrushProperty); } set { SetValue(AlertBrushProperty, value); } }
        public bool Alert { get { return (bool)GetValue(AlertProperty); } set { SetValue(AlertProperty, value); } }

        private const double StartDeg = 150, SweepDeg = 240;

        internal static Color ColorOf(Brush b, Color fallback)
        {
            var s = b as SolidColorBrush;
            return s != null ? s.Color : fallback;
        }

        private static Point At(Point c, double r, double deg)
        {
            double a = deg * Math.PI / 180;
            return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
        }

        private static Geometry Arc(Point c, double r, double fromDeg, double sweep)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(At(c, r, fromDeg), false, false);
                ctx.ArcTo(At(c, r, fromDeg + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, true);
            }
            g.Freeze();
            return g;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            double sw = StrokeWidth;
            // The 240° arc spans 2r wide and r(1 + sin 30°) = 1.5r tall.
            double r = Math.Min((w - sw) / 2, (h - sw) / 1.5);
            if (r <= 2) return;
            var c = new Point(w / 2, sw / 2 + r);

            dc.DrawGeometry(null, new Pen(TrackBrush, sw) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(c, r, StartDeg, SweepDeg));

            double v = Value, max = Maximum;
            if (double.IsNaN(v) || max <= 0) return;
            double f = Math.Max(0, Math.Min(1, v / max));
            if (f < 0.004) f = 0.004;
            Brush fill;
            if (Alert) fill = AlertBrush;
            else
            {
                var lg = new LinearGradientBrush(ColorOf(StartBrush, Colors.SlateBlue), ColorOf(EndBrush, Colors.Coral), new Point(0, 0.5), new Point(1, 0.5));
                lg.Freeze();
                fill = lg;
            }
            dc.DrawGeometry(null, new Pen(fill, sw) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(c, r, StartDeg, SweepDeg * f));
        }
    }

    /// <summary>One line of an <see cref="AreaChart"/>.</summary>
    public sealed class ChartSeries
    {
        public List<double> Values = new List<double>();
        public Brush Brush;
        public bool Area = true;
    }

    /// <summary>
    /// Live multi-series chart: smooth lines (Catmull-Rom) over a fading gradient area, each series on its own scale
    /// (different units share the chart), newest values on the right, a fixed window of <see cref="Capacity"/> points.
    /// </summary>
    public class AreaChart : FrameworkElement
    {
        public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
            "GridBrush", typeof(Brush), typeof(AreaChart), new FrameworkPropertyMetadata(Brushes.LightGray, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush GridBrush { get { return (Brush)GetValue(GridBrushProperty); } set { SetValue(GridBrushProperty, value); } }

        public int Capacity = 120;
        /// <summary>Points the width is divided into at least: a new run grows from the left, then fills and scrolls.</summary>
        public int MinWindow = 60;
        public readonly List<ChartSeries> Series = new List<ChartSeries>();

        public void Refresh() { InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 4 || h <= 4) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // hit-testable surface
            var grid = new Pen(GridBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) };
            for (int g = 1; g <= 3; g++)
            {
                double y = Math.Round(h * g / 4.0) + 0.5;
                dc.DrawLine(grid, new Point(0, y), new Point(w, y));
            }
            int cap = Math.Max(2, Capacity);
            double top = 8, bottom = h - 4;
            foreach (ChartSeries s in Series)
            {
                if (s == null || s.Brush == null || s.Values.Count < 2) continue;
                var vals = s.Values.Skip(Math.Max(0, s.Values.Count - cap)).ToList();
                var valid = vals.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).ToList();
                if (valid.Count < 2) continue;
                double lo = valid.Min(), hi = valid.Max();
                if (hi - lo < 1e-9) { lo -= 1; hi += 1; }
                double pad = (hi - lo) * 0.12;
                lo = Math.Max(lo - pad, valid.Min() >= 0 ? 0 : double.MinValue);
                hi += pad;
                int n = vals.Count;
                var pts = new List<Point>();
                for (int i = 0; i < n; i++)
                {
                    double v = vals[i];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    double x = i * w / Math.Max(n - 1, Math.Min(cap, MinWindow) - 1);
                    double y = bottom - (v - lo) / (hi - lo) * (bottom - top);
                    pts.Add(new Point(x, y));
                }
                if (pts.Count < 2) continue;

                var line = Smooth(pts, false, bottom);
                Color col = ArcGauge.ColorOf(s.Brush, Colors.SlateBlue);
                if (s.Area)
                {
                    var fill = new LinearGradientBrush(Color.FromArgb(0x70, col.R, col.G, col.B), Color.FromArgb(0x00, col.R, col.G, col.B), new Point(0, 0), new Point(0, 1));
                    fill.Freeze();
                    dc.DrawGeometry(fill, null, Smooth(pts, true, bottom));
                }
                dc.DrawGeometry(null, new Pen(s.Brush, 2.2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
                Point last = pts[pts.Count - 1];
                dc.DrawEllipse(s.Brush, null, last, 3.5, 3.5);
            }
        }

        /// <summary>Catmull-Rom spline through the points as cubic Béziers; closed down to the baseline for the area.</summary>
        private static Geometry Smooth(List<Point> p, bool closed, double baseline)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(closed ? new Point(p[0].X, baseline) : p[0], closed, closed);
                if (closed) ctx.LineTo(p[0], false, false);
                for (int i = 0; i < p.Count - 1; i++)
                {
                    Point p0 = i > 0 ? p[i - 1] : p[i], p1 = p[i], p2 = p[i + 1], p3 = i + 2 < p.Count ? p[i + 2] : p2;
                    var c1 = new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6);
                    var c2 = new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6);
                    ctx.BezierTo(c1, c2, p2, true, true);
                }
                if (closed) ctx.LineTo(new Point(p[p.Count - 1].X, baseline), false, false);
            }
            g.Freeze();
            return g;
        }
    }
}
