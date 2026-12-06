using System;
using System.Windows;
using System.Windows.Media;

namespace GearScope.Controls
{
    /// <summary>Circular gauge (0-100), drawn directly: cheap to redraw every second.</summary>
    public class Ring : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Ring),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(Ring),
            new FrameworkPropertyMetadata(6d, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Ring),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(Ring),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
        public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
        public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double t = Thickness;
            double r = (size - t) / 2;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            dc.DrawEllipse(null, new Pen(Track, t), c, r, r);
            double v = Math.Max(0, Math.Min(1, Value / 100d));
            if (double.IsNaN(v) || v <= 0.001) return;
            var pen = new Pen(Stroke, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (v >= 0.999) { dc.DrawEllipse(null, pen, c, r, r); return; }
            double a = v * 2 * Math.PI;
            var start = new Point(c.X, c.Y - r);
            var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(r, r), 0, v > 0.5, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
    }

    /// <summary>History graph (last N values), optional second series.</summary>
    public class Sparkline : FrameworkElement
    {
        public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(double[]), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty Values2Property = DependencyProperty.Register(nameof(Values2), typeof(double[]), typeof(Sparkline),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty MaxProperty = DependencyProperty.Register(nameof(Max), typeof(double), typeof(Sparkline),
            new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Sparkline),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty Stroke2Property = DependencyProperty.Register(nameof(Stroke2), typeof(Brush), typeof(Sparkline),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

        public double[] Values { get => (double[])GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
        public double[] Values2 { get => (double[])GetValue(Values2Property); set => SetValue(Values2Property, value); }
        /// <summary>0 = auto scale (largest value of both series).</summary>
        public double Max { get => (double)GetValue(MaxProperty); set => SetValue(MaxProperty, value); }
        public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
        public Brush Stroke2 { get => (Brush)GetValue(Stroke2Property); set => SetValue(Stroke2Property, value); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            double max = Max;
            if (max <= 0)
            {
                max = 1;
                if (Values != null) foreach (var v in Values) max = Math.Max(max, v);
                if (Values2 != null) foreach (var v in Values2) max = Math.Max(max, v);
                max *= 1.15;
            }
            if (Values2 != null) Draw(dc, Values2, Stroke2, max, w, h);
            if (Values != null) Draw(dc, Values, Stroke, max, w, h);
        }

        static void Draw(DrawingContext dc, double[] vals, Brush brush, double max, double w, double h)
        {
            if (vals.Length < 2) return;
            double step = w / (vals.Length - 1);
            var line = new StreamGeometry();
            var area = new StreamGeometry();
            using (var l = line.Open())
            using (var a = area.Open())
            {
                a.BeginFigure(new Point(0, h), true, true);
                for (int i = 0; i < vals.Length; i++)
                {
                    double v = double.IsNaN(vals[i]) ? 0 : Math.Max(0, Math.Min(max, vals[i]));
                    var p = new Point(i * step, h - 1 - v / max * (h - 2));
                    if (i == 0) l.BeginFigure(p, false, false); else l.LineTo(p, true, true);
                    a.LineTo(p, false, false);
                }
                a.LineTo(new Point(w, h), false, false);
            }
            line.Freeze(); area.Freeze();
            var fill = brush.CloneCurrentValue();
            fill.Opacity = 0.14;
            fill.Freeze();
            dc.DrawGeometry(fill, null, area);
            dc.DrawGeometry(null, new Pen(brush, 1.6) { LineJoin = PenLineJoin.Round }, line);
        }
    }

    /// <summary>Horizontal (or vertical) rounded bar 0-100.</summary>
    public class Bar : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Bar),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(Bar),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(Bar),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty VerticalProperty = DependencyProperty.Register(nameof(Vertical), typeof(bool), typeof(Bar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
        public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
        public bool Vertical { get => (bool)GetValue(VerticalProperty); set => SetValue(VerticalProperty, value); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            double rad = Math.Min(w, h) / 2;
            dc.DrawRoundedRectangle(Track, null, new Rect(0, 0, w, h), rad, rad);
            double v = Math.Max(0, Math.Min(1, Value / 100d));
            if (double.IsNaN(v) || v <= 0) return;
            Rect r = Vertical ? new Rect(0, h - Math.Max(w, h * v), w, Math.Max(w, h * v))
                              : new Rect(0, 0, Math.Max(h, w * v), h);
            dc.DrawRoundedRectangle(Fill, null, r, rad, rad);
        }
    }

    /// <summary>
    /// Loading screen over a block: a skeleton of the block (gray shapes where the ring, lines,
    /// list or chart will be) that pulses softly, then fades out when Ready.
    /// Kind: gauge (CPU / GPU / RAM), list (devices), bars (disks), media, cols (processes), lines.
    /// </summary>
    public class Loader : System.Windows.Controls.Grid
    {
        public static readonly DependencyProperty ReadyProperty = DependencyProperty.Register(nameof(Ready), typeof(bool), typeof(Loader),
            new PropertyMetadata(false, (d, e) => ((Loader)d).OnReady((bool)e.NewValue)));
        public bool Ready { get => (bool)GetValue(ReadyProperty); set => SetValue(ReadyProperty, value); }

        string _kind = "lines";
        public string Kind { get => _kind; set { _kind = value; Build(); } }

        readonly System.Windows.Controls.Grid _shapes = new System.Windows.Controls.Grid();

        public Loader()
        {
            SetResourceReference(BackgroundProperty, "B.Surface");
            Margin = new Thickness(0, 30, 0, 0);
            ClipToBounds = true;
            Children.Add(_shapes);
            Build();
            Loaded += (s, e) => { if (!Ready) Spin(true); };
        }

        static FrameworkElement Box(double w, double h, double r = 4, HorizontalAlignment ha = HorizontalAlignment.Left, Thickness m = default)
        {
            var b = new System.Windows.Controls.Border { Height = h, CornerRadius = new CornerRadius(r), HorizontalAlignment = ha, Margin = m };
            if (w > 0) b.Width = w;
            b.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "B.Track");
            return b;
        }

        static System.Windows.Controls.DockPanel Row(double left, double right, double h, Thickness m)
        {
            var row = new System.Windows.Controls.DockPanel { Margin = m, LastChildFill = false };
            var r = Box(right, h, 4, HorizontalAlignment.Right);
            System.Windows.Controls.DockPanel.SetDock(r, System.Windows.Controls.Dock.Right);
            row.Children.Add(r);
            row.Children.Add(Box(left, h));
            return row;
        }

        static System.Windows.Controls.StackPanel Stack(Thickness m = default) => new System.Windows.Controls.StackPanel { Margin = m };

        void Build()
        {
            _shapes.Children.Clear();
            var root = new System.Windows.Controls.DockPanel();
            switch (Kind)
            {
                case "gauge":
                {
                    var chart = Box(0, 36, 6, HorizontalAlignment.Stretch, new Thickness(0, 10, 0, 0));
                    System.Windows.Controls.DockPanel.SetDock(chart, System.Windows.Controls.Dock.Bottom);
                    root.Children.Add(chart);
                    var top = new System.Windows.Controls.Grid();
                    top.Children.Add(Valign(Box(84, 84, 42)));
                    var right = Stack(new Thickness(100, 0, 0, 0));
                    right.Children.Add(Box(130, 14, 4, HorizontalAlignment.Left, new Thickness(0, 2, 0, 12)));
                    for (int i = 0; i < 3; i++) right.Children.Add(Row(62, 42, 10, new Thickness(0, 0, 0, 11)));
                    top.Children.Add(right);
                    root.Children.Add(top);
                    break;
                }
                case "list":
                {
                    var s = Stack();
                    for (int i = 0; i < 2; i++)
                    {
                        var row = new System.Windows.Controls.DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = false };
                        var c = Box(46, 46, 23);
                        row.Children.Add(c);
                        var pct = Box(36, 16, 4, HorizontalAlignment.Right);
                        pct.VerticalAlignment = VerticalAlignment.Center;
                        System.Windows.Controls.DockPanel.SetDock(pct, System.Windows.Controls.Dock.Right);
                        row.Children.Insert(0, pct);
                        var lines = Stack(new Thickness(12, 4, 0, 0));
                        lines.Children.Add(Box(140, 12, 4, HorizontalAlignment.Left, new Thickness(0, 0, 0, 7)));
                        lines.Children.Add(Box(90, 10));
                        row.Children.Add(lines);
                        s.Children.Add(row);
                    }
                    root.Children.Add(s);
                    break;
                }
                case "bars":
                {
                    var s = Stack();
                    for (int i = 0; i < 4; i++)
                    {
                        s.Children.Add(Row(110, 120, 11, new Thickness(0, 0, 0, 7)));
                        s.Children.Add(Box(0, 6, 3, HorizontalAlignment.Stretch, new Thickness(0, 0, 0, 14)));
                    }
                    root.Children.Add(s);
                    break;
                }
                case "media":
                {
                    var bottom = Stack();
                    System.Windows.Controls.DockPanel.SetDock(bottom, System.Windows.Controls.Dock.Bottom);
                    bottom.Children.Add(Box(0, 4, 2, HorizontalAlignment.Stretch, new Thickness(42, 10, 42, 12)));
                    bottom.Children.Add(Box(42, 42, 21, HorizontalAlignment.Center));
                    root.Children.Add(bottom);
                    var top = new System.Windows.Controls.Grid();
                    top.Children.Add(Valign(Box(84, 84, 12)));
                    var right = Stack(new Thickness(100, 6, 0, 0));
                    right.Children.Add(Box(200, 15, 4, HorizontalAlignment.Left, new Thickness(0, 0, 0, 9)));
                    right.Children.Add(Box(130, 12, 4, HorizontalAlignment.Left, new Thickness(0, 0, 0, 14)));
                    right.Children.Add(Box(80, 10));
                    top.Children.Add(right);
                    root.Children.Add(top);
                    break;
                }
                case "cols":
                {
                    var g = new System.Windows.Controls.Grid();
                    g.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
                    g.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(24) });
                    g.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
                    foreach (int col in new[] { 0, 2 })
                    {
                        var s = Stack();
                        s.Children.Add(Box(40, 10, 4, HorizontalAlignment.Left, new Thickness(0, 0, 0, 12)));
                        for (int i = 0; i < 5; i++)
                        {
                            s.Children.Add(Row(120 - i * 12, 44, 10, new Thickness(0, 0, 0, 5)));
                            s.Children.Add(Box(0, 3, 2, HorizontalAlignment.Stretch, new Thickness(0, 0, 0, 9)));
                        }
                        System.Windows.Controls.Grid.SetColumn(s, col);
                        g.Children.Add(s);
                    }
                    root.Children.Add(g);
                    break;
                }
                default:
                {
                    var s = Stack();
                    s.Children.Add(Box(170, 13, 4, HorizontalAlignment.Left, new Thickness(0, 0, 0, 14)));
                    for (int i = 0; i < 5; i++) s.Children.Add(Row(90 + (i % 2) * 20, 60, 10, new Thickness(0, 0, 0, 11)));
                    root.Children.Add(s);
                    break;
                }
            }
            _shapes.Children.Add(root);
        }

        static FrameworkElement Valign(FrameworkElement e) { e.VerticalAlignment = VerticalAlignment.Top; return e; }

        /// <summary>Soft pulse of the shapes (opacity only: drawn by the render thread, almost free).</summary>
        void Spin(bool on)
        {
            if (on) _shapes.BeginAnimation(OpacityProperty,
                new System.Windows.Media.Animation.DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(750))
                { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                  EasingFunction = new System.Windows.Media.Animation.SineEase() });
            else _shapes.BeginAnimation(OpacityProperty, null);
        }

        void OnReady(bool ready)
        {
            if (!ready) { BeginAnimation(OpacityProperty, null); Opacity = 1; Visibility = Visibility.Visible; Spin(true); return; }
            // window never shown (tray at start, snapshot): no animation clock, hide at once
            if (PresentationSource.FromVisual(this) == null) { Visibility = Visibility.Collapsed; Spin(false); return; }
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(300));
            fade.Completed += (s, e) => { Visibility = Visibility.Collapsed; Spin(false); };
            BeginAnimation(OpacityProperty, fade);
        }
    }

    /// <summary>Progress bar with a knob: click = jump there, wheel = +/- 5 s.</summary>
    public class SeekBar : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(SeekBar),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(SeekBar),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(SeekBar),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty KnobProperty = DependencyProperty.Register(nameof(Knob), typeof(Brush), typeof(SeekBar),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
        public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
        public Brush Knob { get => (Brush)GetValue(KnobProperty); set => SetValue(KnobProperty, value); }

        public event Action<double> Seek;
        public event Action<int> Wheel;
        bool _hover;

        public SeekBar() { Cursor = System.Windows.Input.Cursors.Hand; }

        protected override void OnMouseEnter(System.Windows.Input.MouseEventArgs e) { _hover = true; InvalidateVisual(); }
        protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e) { _hover = false; InvalidateVisual(); }

        protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
        {
            double pad = 6, w = ActualWidth - 2 * pad;
            if (w > 0) Seek?.Invoke(Math.Max(0, Math.Min(1, (e.GetPosition(this).X - pad) / w)));
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e) => e.Handled = true;

        protected override void OnMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
        {
            Wheel?.Invoke(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double pad = 6, w = ActualWidth - 2 * pad, cy = ActualHeight / 2;
            if (w <= 0) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            dc.DrawRoundedRectangle(Track, null, new Rect(pad, cy - 2, w, 4), 2, 2);
            double v = Math.Max(0, Math.Min(1, Value / 100d));
            if (v > 0) dc.DrawRoundedRectangle(Fill, null, new Rect(pad, cy - 2, Math.Max(4, w * v), 4), 2, 2);
            double r = _hover ? 5.5 : 4;
            dc.DrawEllipse(Knob, null, new Point(pad + w * v, cy), r, r);
        }
    }

    /// <summary>White PNG icon tinted with a brush (like Rainmeter ImageTint).</summary>
    public class TintIcon : FrameworkElement
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(ImageSource), typeof(TintIcon),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((TintIcon)d)._mask = null));
        public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(nameof(Brush), typeof(Brush), typeof(TintIcon),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

        public ImageSource Source { get => (ImageSource)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
        public Brush Brush { get => (Brush)GetValue(BrushProperty); set => SetValue(BrushProperty, value); }
        ImageBrush _mask;

        protected override void OnRender(DrawingContext dc)
        {
            if (Source == null || ActualWidth <= 0) return;
            if (_mask == null) { _mask = new ImageBrush(Source) { Stretch = Stretch.Uniform }; _mask.Freeze(); }
            var rect = new Rect(0, 0, ActualWidth, ActualHeight);
            dc.PushOpacityMask(_mask);
            dc.DrawRectangle(Brush, null, rect);
            dc.Pop();
        }
    }
}
