using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GearScope.Monitoring;

namespace GearScope
{
    /// <summary>One value the overlay can show: default line (group), color, unit, alarm.</summary>
    public sealed class OverlayDef
    {
        public string Id, Group, Color, Unit, Prefix = "";
        public int Decimals;
        public double? Alarm;
        /// <summary>The alarm fires below the threshold (FPS, battery) instead of above.</summary>
        public bool AlarmBelow;
        /// <summary>Needs the FPS meter.</summary>
        public bool Frames;
    }

    /// <summary>What the values are computed from.</summary>
    public sealed class OverlayContext
    {
        public MainVM Vm;
        public FrameStats Fps;
        public double? FpsAvg;
        public DateTime? Since;
    }

    /// <summary>The overlay content, like RivaTuner / MSI Afterburner: one line per group, values as
    /// text, small graph or both, alarms in red. Also used for the live preview in the Games page.</summary>
    public sealed class OverlayView : Border
    {
        sealed class Cell
        {
            public OverlayItem Item;
            public OverlayDef Def;
            public TextBlock Text;
            public Polyline Graph;
            public Brush Color;
            public readonly Queue<double> History = new Queue<double>();
        }

        readonly List<Cell> _cells = new List<Cell>();
        const double GraphW = 64, GraphH = 16, FrameGraphW = 96;

        public OverlayView()
        {
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(11, 7, 12, 7);
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        }

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        static readonly Brush ValueBrush = Frozen(Theme.Swatch("Default", "Text"));
        static readonly Brush UnitBrush = Frozen(Theme.Swatch("Default", "Dim"));
        static readonly Brush AlarmBrush = Frozen(Theme.Swatch("Default", "Low"));
        static readonly Brush TrackBrush = Frozen(Color.FromArgb(40, 255, 255, 255));

        public void Build(OverlayProfile p)
        {
            p.Normalize();
            var old = _cells.ToDictionary(c => c.Item.Id, c => c.History);
            _cells.Clear();
            var bg = Theme.Swatch("Default", "Bg");
            Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Math.Max(0, Math.Min(1, p.Opacity))), bg.R, bg.G, bg.B));
            double scale = Math.Max(0.7, Math.Min(2, p.Scale));
            LayoutTransform = Math.Abs(scale - 1) < 0.001 ? Transform.Identity : new ScaleTransform(scale, scale);

            // lines in order of first appearance; same group name = same line
            var rows = new List<(string group, List<Cell> cells)>();
            foreach (var e in p.Entries.Where(x => x.On))
            {
                var def = GameOverlay.Find(e.Id);
                if (def == null) continue;
                string group = e.Group ?? def.Group;
                var cell = new Cell { Item = e, Def = def, Color = Frozen(Theme.Swatch("Default", e.Color ?? def.Color)) };
                if (old.TryGetValue(e.Id, out var h)) foreach (var v in h) cell.History.Enqueue(v);
                var row = rows.FirstOrDefault(r => string.Equals(r.group, group, StringComparison.OrdinalIgnoreCase));
                if (row.cells == null) rows.Add((group, new List<Cell> { cell })); else row.cells.Add(cell);
                _cells.Add(cell);
            }
            if (rows.Count == 0) { Child = null; Visibility = Visibility.Collapsed; return; }
            Visibility = Visibility.Visible;

            Panel root;
            if (p.Horizontal) root = new StackPanel { Orientation = Orientation.Horizontal };
            else
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                root = grid;
            }
            int index = 0;
            foreach (var (group, cells) in rows)
            {
                var vals = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                foreach (var c in cells)
                {
                    var box = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(vals.Children.Count == 0 ? 0 : 10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    if (c.Item.Mode != "text")
                    {
                        double w = c.Def.Id == "frametime" ? FrameGraphW : GraphW;
                        c.Graph = new Polyline { Stroke = c.Color, StrokeThickness = 1.3, StrokeLineJoin = PenLineJoin.Round };
                        var canvas = new Canvas { Width = w, Height = GraphH, ClipToBounds = true, Background = TrackBrush, Margin = new Thickness(0, 0, c.Item.Mode == "both" ? 6 : 0, 0) };
                        canvas.Children.Add(c.Graph);
                        box.Children.Add(new Border { CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = canvas, VerticalAlignment = VerticalAlignment.Center });
                    }
                    if (c.Item.Mode != "graph")
                    {
                        c.Text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                        box.Children.Add(c.Text);
                    }
                    vals.Children.Add(box);
                }
                var label = new TextBlock
                {
                    Text = group, FontSize = 11, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = cells[0].Color, Margin = new Thickness(0, 0, 10, 0), MinWidth = p.Horizontal ? 0 : 30
                };
                if (p.Horizontal)
                {
                    var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(index == 0 ? 0 : 16, 0, 0, 0) };
                    if (group.Length > 0) cell.Children.Add(label);
                    cell.Children.Add(vals);
                    root.Children.Add(cell);
                }
                else
                {
                    var grid = (Grid)root;
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var top = new Thickness(0, index == 0 ? 0 : 3, 0, 0);
                    label.Margin = new Thickness(0, top.Top, 10, 0);
                    vals.Margin = top;
                    Grid.SetRow(label, index); Grid.SetRow(vals, index); Grid.SetColumn(vals, 1);
                    if (group.Length == 0) { Grid.SetColumn(vals, 0); Grid.SetColumnSpan(vals, 2); }
                    else grid.Children.Add(label);
                    grid.Children.Add(vals);
                }
                index++;
            }
            Child = root;
        }

        /// <summary>New values (once a second).</summary>
        public void Update(OverlayContext ctx)
        {
            foreach (var c in _cells)
            {
                double? v = GameOverlay.Value(c.Def.Id, ctx);
                bool alarm = v.HasValue && c.Item.Alarm.HasValue && (c.Def.AlarmBelow ? v < c.Item.Alarm : v > c.Item.Alarm);
                if (c.Text != null)
                {
                    c.Text.Inlines.Clear();
                    string text = GameOverlay.Text(c.Def, v, ctx);
                    if (c.Def.Prefix.Length > 0) c.Text.Inlines.Add(new Run(c.Def.Prefix) { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = UnitBrush });
                    c.Text.Inlines.Add(new Run(text)
                    {
                        FontSize = c.Def.Id == "fps" ? 17 : 14, FontWeight = FontWeights.Bold, Foreground = alarm ? AlarmBrush : ValueBrush
                    });
                    if (v.HasValue && c.Def.Unit.Length > 0 && !text.EndsWith("%")) c.Text.Inlines.Add(new Run(c.Def.Unit) { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = UnitBrush });
                }
                if (c.Graph != null)
                {
                    double[] pts;
                    if (c.Def.Id == "frametime") pts = ctx.Fps?.Frames ?? Array.Empty<double>();
                    else
                    {
                        if (v.HasValue) { c.History.Enqueue(v.Value); while (c.History.Count > 60) c.History.Dequeue(); }
                        pts = c.History.ToArray();
                    }
                    Draw(c, pts, alarm);
                }
            }
        }

        static void Draw(Cell c, double[] pts, bool alarm)
        {
            var canvas = (Canvas)c.Graph.Parent;
            double w = canvas.Width, h = GraphH - 2;
            var points = new PointCollection(pts.Length);
            if (pts.Length >= 2)
            {
                double max = pts.Max(), min = 0;
                if (c.Def.Unit == " %") max = 100;
                else if (c.Def.Id == "frametime") max = Math.Max(max, pts.Average() * 2);
                else max = Math.Max(max * 1.15, 1);
                int cap = c.Def.Id == "frametime" ? pts.Length : 60;
                double step = w / Math.Max(1, cap - 1), x0 = w - step * (pts.Length - 1);
                for (int i = 0; i < pts.Length; i++)
                    points.Add(new Point(x0 + i * step, 1 + h - (Math.Min(max, pts[i]) - min) / (max - min) * h));
            }
            c.Graph.Points = points;
            c.Graph.Stroke = alarm ? AlarmBrush : c.Color;
        }
    }

    /// <summary>Transparent window over the game: always on top, never takes the focus,
    /// clicks go through it to the game.</summary>
    public sealed class OverlayWindow : Window
    {
        public OverlayView View { get; } = new OverlayView();
        IntPtr _game;
        string _corner = "tl";

        public OverlayWindow()
        {
            Title = "GearScope overlay";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            FontFamily = (FontFamily)Application.Current.FindResource("Ui");
            Left = -10000; Top = -10000;
            Content = View;
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                // click-through, out of Alt+Tab, never activated
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80 | 0x08000000 | 0x80000);
            };
            SizeChanged += (s, e) => Place();
        }

        public void Target(IntPtr game, string corner) { _game = game; _corner = corner ?? "tl"; Place(); }

        /// <summary>In the chosen corner of the game's screen, and back on top (games can cover it).</summary>
        public void Place()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return;
            var mon = MonitorFromWindow(_game != IntPtr.Zero ? _game : h, 2);
            var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(mon, ref mi)) return;
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int m = (int)Math.Round(14 * dpi), w = r.Right - r.Left, ht = r.Bottom - r.Top;
            int x = _corner.EndsWith("r") ? mi.Monitor.Right - w - m : mi.Monitor.Left + m;
            int y = _corner.StartsWith("b") ? mi.Monitor.Bottom - ht - m : mi.Monitor.Top + m;
            SetWindowPos(h, new IntPtr(-1), x, y, 0, 0, 0x0001 | 0x0010 | 0x0200);   // TOPMOST, NOSIZE | NOACTIVATE | NOOWNERZORDER
        }

        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MonitorInfo mi);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }

    /// <summary>
    /// Shows the overlay while a game is full screen in front (overlay on, and on for that game),
    /// with the game's own profile or the default one. The FPS meter runs only then, and only
    /// when a frame value is shown.
    /// </summary>
    public static class GameOverlay
    {
        static OverlayDef D(string id, string group, string color, string unit, int dec = 0, double? alarm = null, bool below = false, bool frames = false, string prefix = "")
            => new OverlayDef { Id = id, Group = group, Color = color, Unit = unit, Decimals = dec, Alarm = alarm, AlarmBelow = below, Frames = frames, Prefix = prefix };

        /// <summary>Every value, in default display order. Sections of the editor = default groups.</summary>
        public static readonly OverlayDef[] Catalog =
        {
            D("fps", "FPS", "Accent", "", frames: true, alarm: 30, below: true),
            D("fpsavg", "FPS", "Accent", "", frames: true, prefix: "avg "),
            D("low1", "FPS", "Accent", "", frames: true, prefix: "1% "),
            D("low01", "FPS", "Accent", "", frames: true, prefix: "0.1% "),
            D("frametime", "FPS", "Accent", " ms", 1, frames: true),
            D("cpubusy", "LAT", "Charge", " ms", 1, frames: true, prefix: "CPU "),
            D("gpubusy", "LAT", "Charge", " ms", 1, frames: true, prefix: "GPU "),
            D("latency", "LAT", "Charge", " ms", 0, alarm: 50, frames: true, prefix: "PC "),
            D("cpu", "CPU", "Cpu", " %"),
            D("cpumax", "CPU", "Cpu", " %", prefix: "max "),
            D("cputemp", "CPU", "Cpu", " °C", alarm: 85),
            D("cpuclock", "CPU", "Cpu", " GHz", 2),
            D("cpupower", "CPU", "Cpu", " W"),
            D("gpu", "GPU", "Gpu", " %"),
            D("gputemp", "GPU", "Gpu", " °C", alarm: 83),
            D("gpuhot", "GPU", "Gpu", " °C", alarm: 95, prefix: "hot "),
            D("gpuclock", "GPU", "Gpu", " MHz"),
            D("vram", "GPU", "Gpu", " GB", 1),
            D("vrampct", "GPU", "Gpu", " %", alarm: 95, prefix: "VRAM "),
            D("gpupower", "GPU", "Gpu", " W"),
            D("gpufan", "GPU", "Gpu", " RPM"),
            D("ram", "RAM", "Ram", " %", alarm: 90),
            D("ramused", "RAM", "Ram", " GB", 1),
            D("ping", "NET", "Net", " ms", alarm: 80),
            D("netdown", "NET", "Net", " Mb/s", 1, prefix: "↓ "),
            D("netup", "NET", "Net", " Mb/s", 1, prefix: "↑ "),
            D("battery", "BAT", "Ok", " %", alarm: 20, below: true),
            D("clock", "", "Text", ""),
            D("session", "", "Text", "", prefix: "⏱ "),
        };
        public static OverlayDef Find(string id) => Catalog.FirstOrDefault(d => d.Id == id);
        /// <summary>Editor sections, in order (the default groups; "" = other).</summary>
        public static readonly string[] Sections = { "FPS", "LAT", "CPU", "GPU", "RAM", "NET", "BAT", "" };
        /// <summary>Colors offered for a value (theme keys).</summary>
        public static readonly string[] Colors = { "Accent", "Cpu", "Gpu", "Ram", "Net", "Disk", "Charge", "Ok", "Warn", "Low", "Liked", "Text" };

        static OverlayWindow _win;
        static FpsMeter _fps;
        static DispatcherTimer _timer;
        static GameEntry _game;
        static DateTime _since;
        static IntPtr _hwnd;
        static uint _pid;
        static bool _fpsLogged;
        static double _fpsSum;
        static int _fpsCount;

        /// <summary>The game in front now (null: none).</summary>
        public static GameEntry Current => _game;
        /// <summary>Overlay or game changed (UI refresh).</summary>
        public static event Action StateChanged;
        /// <summary>Last FPS meter error (5 = needs administrator rights), 0 = fine.</summary>
        public static int FpsError { get; private set; }

        /// <summary>The profile used for a game (its own, or the default one).</summary>
        public static OverlayProfile ProfileFor(GameEntry g) => (g?.Profile ?? Settings.Current.Overlay).Normalize();

        /// <summary>A full-screen app came in front (pid 0: none any more). UI thread.</summary>
        public static void OnGame(uint pid, IntPtr hwnd)
        {
            if (_game != null) Games.Stopped(_game, _since);
            _game = null;
            StopFps();
            _pid = pid; _hwnd = hwnd;
            _fpsSum = 0; _fpsCount = 0;
            if (pid != 0)
            {
                _game = Games.Started(pid);
                _since = DateTime.Now;
                if (_game != null) Log.Write("game in front: " + _game.Name + " (" + _game.Exe + ")");
            }
            Refresh();
        }

        /// <summary>Applies the settings now (overlay switched, profile edited, game changed).</summary>
        public static void Refresh()
        {
            var g = _game;
            bool show = Settings.Current.OverlayEnabled && g != null && g.Overlay && !g.Hidden;
            if (!show)
            {
                _win?.Hide();
                _timer?.Stop();
                StopFps();
                if (App.Engine != null) { App.Engine.OverlayActive = false; App.Engine.OverlayPing = false; }
                StateChanged?.Invoke();
                return;
            }
            var p = ProfileFor(g);
            _win ??= new OverlayWindow();
            _win.View.Build(p);
            var on = p.Entries.Where(e => e.On).Select(e => Find(e.Id)).Where(d => d != null).ToList();
            bool wantFps = on.Any(d => d.Frames);
            if (wantFps && _fps == null && _pid != 0)
            {
                _fps = new FpsMeter(_pid);
                _fpsLogged = false;
                if (!_fps.Start()) { FpsError = _fps.Error; _fps = null; }
                else FpsError = 0;
            }
            else if (!wantFps) StopFps();
            Update();
            if (!_win.IsVisible) _win.Show();
            _win.Target(_hwnd, p.Corner);
            if (_timer == null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
                _timer.Tick += (s, e) => { Update(); _win?.Place(); };
            }
            _timer.Start();
            if (App.Engine != null)
            {
                App.Engine.OverlayPing = on.Any(d => d.Id == "ping");
                App.Engine.OverlayActive = true;
                App.Engine.Wake();
            }
            StateChanged?.Invoke();
        }

        static void Update()
        {
            if (_win == null) return;
            var st = _fps?.Stats();
            if (st != null) { _fpsSum += st.Fps; _fpsCount++; }
            if (_fps != null && !_fpsLogged && (DateTime.Now - _since).TotalSeconds > 8)
            {
                _fpsLogged = true;
                Log.Write("fps " + _game?.Exe + ": " + (st != null
                    ? st.Fps.ToString("0") + " fps, 1% low " + st.Low1.ToString("0") + ", cpu " + (st.CpuMs?.ToString("0.0") ?? "-") + " ms, wait " + (st.WaitMs?.ToString("0.0") ?? "-") + " ms"
                    : "no frames seen"));
            }
            _win.View.Update(new OverlayContext { Vm = App.VM, Fps = st, FpsAvg = _fpsCount > 0 ? _fpsSum / _fpsCount : (double?)null, Since = _since });
        }

        static void StopFps()
        {
            if (_fps == null) return;
            // stopped right away: a new session (next game) uses the same name
            _fps.Dispose();
            _fps = null;
        }

        /// <summary>Shortcut: overlay on / off (saved).</summary>
        public static void Toggle()
        {
            Settings.Current.OverlayEnabled = !Settings.Current.OverlayEnabled;
            Settings.Save();
            Refresh();
        }

        /// <summary>App exit: play time saved, trace session stopped.</summary>
        public static void Shutdown()
        {
            if (_game != null) Games.Stopped(_game, _since);
            _game = null;
            _fps?.Dispose();
            _fps = null;
        }

        /// <summary>GPU time per frame: frame time x GPU load (the GPU was busy that share of the frame).</summary>
        static double? GpuMs(MainVM vm, FrameStats f) => f == null || vm.Gpu.Load <= 0 ? (double?)null : Math.Min(f.FrameMs, f.FrameMs * vm.Gpu.Load / 100);

        static double? Pos(float? v) => v.HasValue && v.Value > 0 ? v.Value : (double?)null;

        /// <summary>Numeric value of an item (null = unknown).</summary>
        public static double? Value(string id, OverlayContext c)
        {
            var vm = c.Vm; var f = c.Fps;
            var cpu = vm.Cpu.Raw; var gpu = vm.Gpu.Raw;
            switch (id)
            {
                case "fps": return f?.Fps;
                case "fpsavg": return c.FpsAvg;
                case "low1": return f?.Low1;
                case "low01": return f?.Low01;
                case "frametime": return f?.FrameMs;
                case "cpubusy": return f?.CpuMs;
                case "gpubusy": return GpuMs(vm, f);
                case "latency":
                    // CPU work + wait for a free slot in the GPU queue + GPU work (estimate, no display events)
                    return f?.CpuMs is double lc && GpuMs(vm, f) is double lg ? lc + (f.WaitMs ?? 0) + lg : (double?)null;
                case "cpu": return vm.Cpu.Load;
                case "cpumax": return vm.Cpu.Threads.Count > 0 ? vm.Cpu.Threads.Max(t => t.Value) : (double?)null;
                case "cputemp": return Pos(cpu?.Temp);
                case "cpuclock": return Pos(cpu?.ClockMHz) / 1000;
                case "cpupower": return Pos(cpu?.PowerW);
                case "gpu": return vm.Gpu.Load;
                case "gputemp": return Pos(gpu?.Temp);
                case "gpuhot": return Pos(gpu?.HotSpot);
                case "gpuclock": return Pos(gpu?.ClockMHz);
                case "vram": return Pos(gpu?.MemUsedMB) / 1024;
                case "vrampct": return gpu?.MemUsedMB > 0 && gpu.MemTotalMB > 0 ? gpu.MemUsedMB / gpu.MemTotalMB * 100 : null;
                case "gpupower": return Pos(gpu?.PowerW);
                case "gpufan": return gpu?.FanRpm > 0 ? gpu.FanRpm : gpu?.FanPct;
                case "ram": return vm.Ram.TotalBytes > 0 ? vm.Ram.Pct : (double?)null;
                case "ramused": return vm.Ram.UsedBytes > 0 ? vm.Ram.UsedBytes / 1073741824d : (double?)null;
                case "ping": return vm.Net.PingMs;
                case "netdown": return vm.Net.DownMbit;
                case "netup": return vm.Net.UpMbit;
                case "battery":
                    var d = vm.Devices.Where(x => x.Online).OrderBy(x => x.Pct).FirstOrDefault();
                    return d?.Pct;
                case "clock": return 0;
                case "session": return c.Since.HasValue ? (DateTime.Now - c.Since.Value).TotalMinutes : (double?)null;
            }
            return null;
        }

        /// <summary>The value as shown.</summary>
        public static string Text(OverlayDef d, double? v, OverlayContext c)
        {
            if (d.Id == "clock") return DateTime.Now.ToString("HH:mm");
            if (!v.HasValue) return "--";
            if (d.Id == "session") { int m = (int)v.Value; return m >= 60 ? (m / 60) + " h " + (m % 60).ToString("00") : m + " min"; }
            if (d.Id == "gpufan" && c.Vm.Gpu.Raw?.FanRpm is not > 0) return Math.Round(v.Value) + " %";
            int dec = d.Decimals;
            if ((d.Id == "netdown" || d.Id == "netup") && v.Value >= 100) dec = 0;
            return v.Value.ToString(dec == 0 ? "0" : dec == 1 ? "0.0" : "0.00");
        }
    }
}
