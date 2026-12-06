using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace GearScope
{
    /// <summary>
    /// Widget placement help: moving a widget shows a grid over its screen (center lines,
    /// quarters, faint 40 px grid) and snaps it to the vertical / horizontal center and to
    /// the screen edges; the center line lights up when the widget is centered on it.
    /// </summary>
    public static class Placement
    {
        static GridOverlay _overlay;
        const double SnapDist = 14;

        /// <summary>Work area (without the taskbar) of the screen holding the window, in WPF units.</summary>
        public static Rect ScreenOf(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            var wa = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            var src = PresentationSource.FromVisual(w);
            var m = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            return new Rect(m.Transform(new Point(wa.Left, wa.Top)), m.Transform(new Point(wa.Right, wa.Bottom)));
        }

        public static void CenterH(Window w) { var r = ScreenOf(w); w.Left = Math.Round(r.Left + (r.Width - w.ActualWidth) / 2); }
        public static void CenterV(Window w) { var r = ScreenOf(w); w.Top = Math.Round(r.Top + (r.Height - w.ActualHeight) / 2); }

        public static bool GridShown => _overlay != null && _overlay.IsVisible;

        public static void ShowGrid(Window w, bool show)
        {
            if (!show) { _overlay?.Hide(); return; }
            _overlay ??= new GridOverlay();
            _overlay.ShowOn(ScreenOf(w));
            // keep the widget above the grid
            if (w.Topmost) { w.Topmost = false; w.Topmost = true; }
            Highlight(w);
        }

        static void Highlight(Window w)
        {
            if (_overlay == null || !_overlay.IsVisible) return;
            var r = ScreenOf(w);
            bool h = Math.Abs(w.Left + w.ActualWidth / 2 - (r.Left + r.Width / 2)) < 1;
            bool v = Math.Abs(w.Top + w.ActualHeight / 2 - (r.Top + r.Height / 2)) < 1;
            _overlay.SetHighlight(h, v);
        }

        /// <summary>Drag to move with snapping; a click without moving is left to the widget.</summary>
        public static void Attach(Window w, UIElement handle, Action moved)
        {
            Point start = default, origin = default;
            bool down = false, dragging = false, gridWasShown = false, wasTop = false;
            Matrix toWpf = Matrix.Identity;

            handle.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount > 1) return;
                down = true;
                dragging = false;
                toWpf = PresentationSource.FromVisual(w)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                start = w.PointToScreen(e.GetPosition(w));
                origin = new Point(w.Left, w.Top);
            };
            handle.MouseMove += (s, e) =>
            {
                if (!down || e.LeftButton != MouseButtonState.Pressed) return;
                var now = w.PointToScreen(e.GetPosition(w));
                var d = toWpf.Transform(new Point(now.X - start.X, now.Y - start.Y));
                if (!dragging)
                {
                    if (Math.Abs(d.X) < 4 && Math.Abs(d.Y) < 4) return;
                    dragging = true;
                    handle.CaptureMouse();
                    gridWasShown = GridShown;
                    wasTop = w.Topmost;
                    ShowGrid(w, true);
                    w.Topmost = true;
                }
                var r = ScreenOf(w);
                double x = origin.X + d.X, y = origin.Y + d.Y, ww = w.ActualWidth, hh = w.ActualHeight;
                double cx = r.Left + (r.Width - ww) / 2, cy = r.Top + (r.Height - hh) / 2;
                if (Math.Abs(x - cx) < SnapDist) x = cx;
                else if (Math.Abs(x - r.Left) < SnapDist) x = r.Left;
                else if (Math.Abs(x + ww - r.Right) < SnapDist) x = r.Right - ww;
                if (Math.Abs(y - cy) < SnapDist) y = cy;
                else if (Math.Abs(y - r.Top) < SnapDist) y = r.Top;
                else if (Math.Abs(y + hh - r.Bottom) < SnapDist) y = r.Bottom - hh;
                w.Left = Math.Round(x);
                w.Top = Math.Round(y);
                Highlight(w);
            };
            handle.MouseLeftButtonUp += (s, e) =>
            {
                if (!dragging) { down = false; return; }
                down = dragging = false;
                handle.ReleaseMouseCapture();
                w.Topmost = wasTop;
                if (!gridWasShown) ShowGrid(w, false);
                moved();
                e.Handled = true;
            };
            handle.LostMouseCapture += (s, e) => { if (dragging) { dragging = down = false; w.Topmost = wasTop; if (!gridWasShown) ShowGrid(w, false); moved(); } };
        }
    }

    /// <summary>Full-screen, click-through drawing of the placement grid.</summary>
    public class GridOverlay : Window
    {
        readonly GridVisual _visual = new GridVisual();

        public GridOverlay()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            IsHitTestVisible = false;
            Content = _visual;
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
                SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            };
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

        public void ShowOn(Rect r)
        {
            Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
            if (!IsVisible) Show();
            _visual.InvalidateVisual();
        }

        public void SetHighlight(bool h, bool v)
        {
            if (_visual.H == h && _visual.V == v) return;
            _visual.H = h; _visual.V = v;
            _visual.InvalidateVisual();
        }

        class GridVisual : FrameworkElement
        {
            public bool H, V;

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight;
                var accent = Theme.Brush("Accent");
                var faint = new Pen(new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)), 1);
                var quarter = new Pen(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), 1) { DashStyle = new DashStyle(new double[] { 6, 6 }, 0) };
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), null, new Rect(0, 0, w, h));
                for (double x = w / 2 % 40; x < w; x += 40) dc.DrawLine(faint, new Point(x + 0.5, 0), new Point(x + 0.5, h));
                for (double y = h / 2 % 40; y < h; y += 40) dc.DrawLine(faint, new Point(0, y + 0.5), new Point(w, y + 0.5));
                foreach (var f in new[] { 0.25, 0.75 })
                {
                    dc.DrawLine(quarter, new Point(w * f, 0), new Point(w * f, h));
                    dc.DrawLine(quarter, new Point(0, h * f), new Point(w, h * f));
                }
                // center lines: brighter and thicker when the widget is centered on them
                var on = accent.CloneCurrentValue(); on.Freeze();
                var dim = accent.CloneCurrentValue(); dim.Opacity = 0.55; dim.Freeze();
                dc.DrawLine(new Pen(H ? on : dim, H ? 3 : 1.5), new Point(w / 2, 0), new Point(w / 2, h));
                dc.DrawLine(new Pen(V ? on : dim, V ? 3 : 1.5), new Point(0, h / 2), new Point(w, h / 2));
                dc.DrawEllipse(null, new Pen(H && V ? on : dim, H && V ? 3 : 1.5), new Point(w / 2, h / 2), 40, 40);
            }
        }
    }
}
