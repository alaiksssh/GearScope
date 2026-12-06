using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GearScope.Monitoring;

namespace GearScope.Controls
{
    /// <summary>
    /// Battery level over time (24 h or 7 days). The line breaks where the device was off,
    /// charging parts use the charge color. With Axis, draws percent and time labels.
    /// </summary>
    public class TimeChart : FrameworkElement
    {
        public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(nameof(Samples), typeof(IReadOnlyList<BatteryHistory.Sample>), typeof(TimeChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty HoursProperty = DependencyProperty.Register(nameof(Hours), typeof(double), typeof(TimeChart),
            new FrameworkPropertyMetadata(24d, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(TimeChart),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ChargeStrokeProperty = DependencyProperty.Register(nameof(ChargeStroke), typeof(Brush), typeof(TimeChart),
            new FrameworkPropertyMetadata(Brushes.Gold, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty AxisProperty = DependencyProperty.Register(nameof(Axis), typeof(bool), typeof(TimeChart),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public IReadOnlyList<BatteryHistory.Sample> Samples { get => (IReadOnlyList<BatteryHistory.Sample>)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
        public double Hours { get => (double)GetValue(HoursProperty); set => SetValue(HoursProperty, value); }
        public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
        public Brush ChargeStroke { get => (Brush)GetValue(ChargeStrokeProperty); set => SetValue(ChargeStrokeProperty, value); }
        public bool Axis { get => (bool)GetValue(AxisProperty); set => SetValue(AxisProperty, value); }

        public TimeChart() { SetResourceReference(ChargeStrokeProperty, "B.Charge"); }

        FormattedText Text(string s, double size, Brush b) =>
            new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, b,
                              VisualTreeHelper.GetDpi(this).PixelsPerDip);

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            var dim = Theme.Brush("Dim");
            var track = Theme.Brush("Track");
            bool axis = Axis;
            var pr = axis ? new Rect(36, 8, Math.Max(10, w - 44), Math.Max(10, h - 30)) : new Rect(0, 0, w, h);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            var now = DateTime.UtcNow;
            var span = TimeSpan.FromHours(Math.Max(1, Hours));
            var from = now - span;
            double X(DateTime t) => pr.Left + Math.Max(0, Math.Min(1, (t - from).TotalSeconds / span.TotalSeconds)) * pr.Width;
            double Y(int p) => pr.Bottom - Math.Max(0, Math.Min(100, p)) / 100d * pr.Height;

            if (axis)
            {
                var grid = new Pen(track, 1);
                foreach (int p in new[] { 0, 50, 100 })
                {
                    double y = Math.Round(Y(p)) + 0.5;
                    dc.DrawLine(grid, new Point(pr.Left, y), new Point(pr.Right, y));
                    var ft = Text(p + " %", 10, dim);
                    dc.DrawText(ft, new Point(pr.Left - 6 - ft.Width, y - ft.Height / 2));
                }
                var culture = new CultureInfo(Loc.Current == "fr" ? "fr-FR" : "en-US");
                var localFrom = from.ToLocalTime();
                bool week = span.TotalHours > 48;
                DateTime tick = week ? localFrom.Date.AddDays(1) : localFrom.Date.AddHours((Math.Floor(localFrom.Hour / 6.0) + 1) * 6);
                while (tick.ToUniversalTime() < now)
                {
                    double x = Math.Round(X(tick.ToUniversalTime())) + 0.5;
                    dc.DrawLine(grid, new Point(x, pr.Top), new Point(x, pr.Bottom));
                    var ft = Text(week ? tick.ToString("ddd d", culture) : tick.ToString("HH:mm", culture), 10, dim);
                    if (x - ft.Width / 2 > pr.Left - 10 && x + ft.Width / 2 < w)
                        dc.DrawText(ft, new Point(x - ft.Width / 2, pr.Bottom + 5));
                    tick = week ? tick.AddDays(1) : tick.AddHours(6);
                }
            }
            else
            {
                var bg = track.CloneCurrentValue(); bg.Opacity = 0.5; bg.Freeze();
                dc.DrawRoundedRectangle(bg, null, pr, 4, 4);
            }

            var s = Samples;
            bool any = false;
            if (s != null && s.Count > 0)
            {
                // continuous runs (a gap longer than GapAfter = device or app off)
                var runs = new List<List<BatteryHistory.Sample>>();
                List<BatteryHistory.Sample> run = null;
                for (int i = 0; i < s.Count; i++)
                {
                    if (run == null || s[i].T - run[run.Count - 1].T > BatteryHistory.GapAfter) runs.Add(run = new List<BatteryHistory.Sample>());
                    run.Add(s[i]);
                }
                // the last run goes on to "now" when the last sample is recent
                if (run != null && now - run[run.Count - 1].T < BatteryHistory.GapAfter)
                {
                    var last = run[run.Count - 1];
                    run.Add(new BatteryHistory.Sample { T = now, Pct = last.Pct, Charging = last.Charging });
                }
                var pen = new Pen(Stroke, axis ? 2 : 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                var chg = new Pen(ChargeStroke, axis ? 2 : 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                var fill = Stroke.CloneCurrentValue(); fill.Opacity = 0.13; fill.Freeze();
                foreach (var r in runs)
                {
                    if (r.Count < 2 || r[r.Count - 1].T < from) continue;
                    any = true;
                    var area = new StreamGeometry();
                    using (var a = area.Open())
                    {
                        a.BeginFigure(new Point(X(r[0].T), pr.Bottom), true, true);
                        foreach (var p in r) a.LineTo(new Point(X(p.T), Y(p.Pct)), false, false);
                        a.LineTo(new Point(X(r[r.Count - 1].T), pr.Bottom), false, false);
                    }
                    area.Freeze();
                    dc.DrawGeometry(fill, null, area);
                    for (int i = 1; i < r.Count; i++)
                        dc.DrawLine(r[i - 1].Charging ? chg : pen, new Point(X(r[i - 1].T), Y(r[i - 1].Pct)), new Point(X(r[i].T), Y(r[i].Pct)));
                }
            }
            if (!any)
            {
                var ft = Text(Loc.T(axis ? "Bat.Empty" : "Bat.EmptyShort"), axis ? 12 : 10, dim);
                ft.MaxTextWidth = Math.Max(10, pr.Width - 20);
                ft.TextAlignment = TextAlignment.Center;
                dc.DrawText(ft, new Point(pr.Left + 10, pr.Top + (pr.Height - ft.Height) / 2));
            }
        }
    }

    /// <summary>
    /// Rich tooltip: bold title, text, then a mini graph (the last 60 s, or the battery
    /// over 24 h when Samples is set) and a small caption.
    /// </summary>
    public class GraphTip : StackPanel
    {
        static readonly PropertyChangedCallback Changed = (d, e) => ((GraphTip)d).Update();
        static DependencyProperty Reg<T>(string name, T def) =>
            DependencyProperty.Register(name, typeof(T), typeof(GraphTip), new PropertyMetadata(def, Changed));

        public static readonly DependencyProperty TitleProperty = Reg<string>(nameof(Title), null);
        public static readonly DependencyProperty BodyProperty = Reg<string>(nameof(Body), null);
        public static readonly DependencyProperty CaptionProperty = Reg<string>(nameof(Caption), null);
        public static readonly DependencyProperty ValuesProperty = Reg<double[]>(nameof(Values), null);
        public static readonly DependencyProperty Values2Property = Reg<double[]>(nameof(Values2), null);
        public static readonly DependencyProperty MaxProperty = Reg(nameof(Max), 100d);
        public static readonly DependencyProperty StrokeProperty = Reg<Brush>(nameof(Stroke), Brushes.White);
        public static readonly DependencyProperty Stroke2Property = Reg<Brush>(nameof(Stroke2), Brushes.Gray);
        public static readonly DependencyProperty SamplesProperty = Reg<IReadOnlyList<BatteryHistory.Sample>>(nameof(Samples), null);

        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public string Body { get => (string)GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
        public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
        public double[] Values { get => (double[])GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
        public double[] Values2 { get => (double[])GetValue(Values2Property); set => SetValue(Values2Property, value); }
        public double Max { get => (double)GetValue(MaxProperty); set => SetValue(MaxProperty, value); }
        public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
        public Brush Stroke2 { get => (Brush)GetValue(Stroke2Property); set => SetValue(Stroke2Property, value); }
        public IReadOnlyList<BatteryHistory.Sample> Samples { get => (IReadOnlyList<BatteryHistory.Sample>)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }

        readonly TextBlock _title = new TextBlock { FontWeight = FontWeights.Bold };
        readonly TextBlock _body = new TextBlock();
        readonly Sparkline _spark = new Sparkline { Width = 230, Height = 40, Margin = new Thickness(0, 7, 0, 0) };
        readonly TimeChart _chart = new TimeChart { Width = 230, Height = 40, Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Collapsed };
        readonly TextBlock _caption = new TextBlock { FontSize = 10, Margin = new Thickness(0, 3, 0, 0) };

        public GraphTip()
        {
            MinWidth = 230;
            _caption.SetResourceReference(TextBlock.ForegroundProperty, "B.Dim");
            _caption.SetResourceReference(TextBlock.TextProperty, "L.Tip.Last60");
            Children.Add(_title);
            Children.Add(_body);
            Children.Add(_spark);
            Children.Add(_chart);
            Children.Add(_caption);
        }

        void Update()
        {
            _title.Text = Title;
            _title.Visibility = string.IsNullOrEmpty(Title) ? Visibility.Collapsed : Visibility.Visible;
            _body.Text = Body;
            _body.Visibility = string.IsNullOrEmpty(Body) ? Visibility.Collapsed : Visibility.Visible;
            if (Caption != null) _caption.Text = Caption;
            bool battery = Samples != null;
            _spark.Visibility = battery ? Visibility.Collapsed : Visibility.Visible;
            _chart.Visibility = battery ? Visibility.Visible : Visibility.Collapsed;
            if (battery)
            {
                _chart.Samples = Samples;
                _chart.Stroke = Stroke;
            }
            else
            {
                _spark.Values = Values;
                _spark.Values2 = Values2;
                _spark.Max = Max;
                _spark.Stroke = Stroke;
                _spark.Stroke2 = Stroke2;
            }
        }
    }
}
