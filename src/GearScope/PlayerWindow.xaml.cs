using System;
using System.Windows;
using System.Windows.Input;

namespace GearScope
{
    /// <summary>Music player widget (same layout as the Rainmeter player skin).</summary>
    public partial class PlayerWindow : Window
    {
        public PlayerWindow(MainVM vm)
        {
            InitializeComponent();
            DataContext = vm;
            var s = Settings.Current;
            Topmost = s.PlayerTopmost;
            Widgets.Place(this, s.PlayerX, s.PlayerY, () =>
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Left + (wa.Width - ActualWidth) / 2;
                Top = wa.Top + wa.Height * 0.75 - ActualHeight - 12;
                SavePosition();
            });
            Seek.Seek += f => App.Engine.MediaCommand("seek", f);
            Seek.Wheel += d => App.Engine.MediaCommand(d > 0 ? "fwd" : "back");
            IsVisibleChanged += (o, e) => App.Instance.UpdateMode();
            Closing += (o, e) => { if (App.Instance.Ending) return; e.Cancel = true; App.Instance.ClosePlayer(); };
            Widgets.NoActivate(this);
            Placement.Attach(this, Frame, Moved);
            ApplyLook();
            SourceInitialized += (o, e) => ApplyLook();
        }

        /// <summary>Size and opacity from the settings.</summary>
        public void ApplyLook()
        {
            var s = Settings.Current;
            Widgets.ApplyLook(this, Frame, s.PlayerScale, s.PlayerOpacity);
        }

        public void SavePosition()
        {
            if (Widgets.Waiting(this)) return;
            Settings.Current.PlayerX = Left;
            Settings.Current.PlayerY = Top;
            Settings.Save();
        }

        void Moved() { Widgets.Settle(this); SavePosition(); }

        void Frame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) App.Instance.ShowMain();
        }

        void Grid_Click(object sender, RoutedEventArgs e) => Placement.ShowGrid(this, GridItem.IsChecked);
        void CenterH_Click(object sender, RoutedEventArgs e) { Placement.CenterH(this); Moved(); }
        void CenterV_Click(object sender, RoutedEventArgs e) { Placement.CenterV(this); Moved(); }
        void Center_Click(object sender, RoutedEventArgs e) { Placement.CenterH(this); Placement.CenterV(this); Moved(); }

        void Cmd_Click(object sender, RoutedEventArgs e) => App.Engine.MediaCommand((string)((FrameworkElement)sender).Tag);
        void OpenSource_Click(object sender, MouseButtonEventArgs e) { App.Engine.MediaCommand("open"); e.Handled = true; }
        void Like_Click(object sender, RoutedEventArgs e) => App.Engine.MediaCommand("like");
        void Heart_Enter(object sender, MouseEventArgs e) => App.Engine.MediaCommand("peek");
        void Open_Click(object sender, RoutedEventArgs e) => App.Instance.ShowMain();

        void Top_Click(object sender, RoutedEventArgs e)
        {
            Topmost = TopItem.IsChecked;
            Settings.Current.PlayerTopmost = Topmost;
            Settings.Save();
        }

        void Cover_Click(object sender, RoutedEventArgs e)
        {
            Settings.Current.UseCoverColor = CoverItem.IsChecked;
            Settings.Save();
            App.VM.Media.UpdateAccent();
        }

        void ClosePlayer_Click(object sender, RoutedEventArgs e) => App.Instance.ClosePlayer();
        void Exit_Click(object sender, RoutedEventArgs e) => App.Instance.ExitApp();

        protected override void OnContextMenuOpening(System.Windows.Controls.ContextMenuEventArgs e)
        {
            TopItem.IsChecked = Topmost;
            GridItem.IsChecked = Placement.GridShown;
            CoverItem.IsChecked = Settings.Current.UseCoverColor;
            base.OnContextMenuOpening(e);
        }
    }

    static class Widgets
    {
        public static bool OnScreen(double x, double y) =>
            x > SystemParameters.VirtualScreenLeft - 50 && x < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
            && y > SystemParameters.VirtualScreenTop - 20 && y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40;

        /// <summary>Widgets shown away from their saved place, waiting for its screen.</summary>
        static readonly System.Collections.Generic.HashSet<Window> _waiting = new();

        /// <summary>True while the widget waits for its screen: its place then is not the user's and
        /// must not overwrite the saved one.</summary>
        public static bool Waiting(Window w) => _waiting.Contains(w);

        /// <summary>The user placed the widget (drag, centring): that place is the one to keep.</summary>
        public static void Settle(Window w) => _waiting.Remove(w);

        /// <summary>Puts a widget where the user left it. A saved place on no screen at start (a monitor
        /// still waking up after the logon) is kept: the widget shows at its default place without saving
        /// it, and goes back as soon as that screen appears.</summary>
        public static void Place(Window w, double? x, double? y, Action placeDefault)
        {
            if (x.HasValue && y.HasValue && OnScreen(x.Value, y.Value))
            {
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = x.Value;
                w.Top = y.Value;
                return;
            }
            w.Loaded += (o, e) => placeDefault();
            if (!x.HasValue || !y.HasValue) return;
            _waiting.Add(w);
            // (the selftest's widget, with read-only settings, stays out of the user's log)
            if (!Settings.ReadOnly) Log.Write(w.GetType().Name + ": saved place " + x + "," + y + " is on no screen yet, kept until it appears");
            EventHandler displays = null;
            displays = (o, e) => w.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_waiting.Contains(w)) { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= displays; return; }
                if (!OnScreen(x.Value, y.Value)) return;
                w.Left = x.Value;
                w.Top = y.Value;
                _waiting.Remove(w);
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= displays;
                Log.Write(w.GetType().Name + ": back to its saved place");
            }), System.Windows.Threading.DispatcherPriority.Background);
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += displays;
        }

        /// <summary>Scales the widget (0.8 - 1.5) and fades it (0.3 - 1).</summary>
        public static void ApplyLook(Window w, FrameworkElement frame, double scale, double opacity)
        {
            scale = Math.Max(0.8, Math.Min(1.5, scale));
            frame.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? System.Windows.Media.Transform.Identity : new System.Windows.Media.ScaleTransform(scale, scale);
            frame.Opacity = Math.Max(0.3, Math.Min(1, opacity));
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(System.IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int SetWindowLong(System.IntPtr h, int i, int v);

        /// <summary>Widgets do not take the focus when they appear (a game in front keeps it)
        /// and stay out of Alt+Tab.</summary>
        public static void NoActivate(Window w)
        {
            w.SourceInitialized += (o, e) =>
            {
                var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80;
                SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
            };
            w.ShowActivated = false;
        }
    }
}
