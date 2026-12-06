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
            if (s.PlayerX.HasValue && s.PlayerY.HasValue && Widgets.OnScreen(s.PlayerX.Value, s.PlayerY.Value))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = s.PlayerX.Value;
                Top = s.PlayerY.Value;
            }
            else
            {
                Loaded += (o, e) =>
                {
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + (wa.Width - ActualWidth) / 2;
                    Top = wa.Top + wa.Height * 0.75 - ActualHeight - 12;
                    SavePosition();
                };
            }
            Seek.Seek += f => App.Engine.MediaCommand("seek", f);
            Seek.Wheel += d => App.Engine.MediaCommand(d > 0 ? "fwd" : "back");
            IsVisibleChanged += (o, e) => App.Instance.UpdateMode();
            Closing += (o, e) => { e.Cancel = true; App.Instance.ClosePlayer(); };
            Widgets.NoActivate(this);
            Placement.Attach(this, Frame, SavePosition);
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
            Settings.Current.PlayerX = Left;
            Settings.Current.PlayerY = Top;
            Settings.Save();
        }

        void Frame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) App.Instance.ShowMain();
        }

        void Grid_Click(object sender, RoutedEventArgs e) => Placement.ShowGrid(this, GridItem.IsChecked);
        void CenterH_Click(object sender, RoutedEventArgs e) { Placement.CenterH(this); SavePosition(); }
        void CenterV_Click(object sender, RoutedEventArgs e) { Placement.CenterV(this); SavePosition(); }
        void Center_Click(object sender, RoutedEventArgs e) { Placement.CenterH(this); Placement.CenterV(this); SavePosition(); }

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
