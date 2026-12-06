using System.Windows;
using System.Windows.Input;

namespace GearScope
{
    /// <summary>Desktop bar widget (like the Rainmeter bar): drag to move, double-click to open the app.</summary>
    public partial class CompactWindow : Window
    {
        public CompactWindow(MainVM vm)
        {
            InitializeComponent();
            DataContext = vm;
            var s = Settings.Current;
            Topmost = s.CompactTopmost;
            ApplyCells();
            if (s.CompactX.HasValue && s.CompactY.HasValue && Widgets.OnScreen(s.CompactX.Value, s.CompactY.Value))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = s.CompactX.Value;
                Top = s.CompactY.Value;
            }
            else
            {
                // first time: centered, at 3/4 of the screen height
                Loaded += (o, e) =>
                {
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + (wa.Width - ActualWidth) / 2;
                    Top = wa.Top + wa.Height * 0.75;
                    SavePosition();
                };
            }
            IsVisibleChanged += (o, e) => App.Instance.UpdateMode();
            Closing += (o, e) => { e.Cancel = true; App.Instance.CloseCompact(); };
            Widgets.NoActivate(this);
            Placement.Attach(this, Frame, SavePosition);
            ApplyLook();
            SourceInitialized += (o, e) => ApplyLook();
        }

        /// <summary>Size and opacity from the settings.</summary>
        public void ApplyLook()
        {
            var s = Settings.Current;
            Widgets.ApplyLook(this, Frame, s.CompactScale, s.CompactOpacity);
        }

        /// <summary>Shows the cells chosen in Widgets > Desktop bar.</summary>
        public void ApplyCells()
        {
            var s = Settings.Current;
            CellCpu.Visibility = s.BarCpu ? Visibility.Visible : Visibility.Collapsed;
            CellGpu.Visibility = s.BarGpu ? Visibility.Visible : Visibility.Collapsed;
            CellRam.Visibility = s.BarRam ? Visibility.Visible : Visibility.Collapsed;
            CellDevices.Visibility = s.BarDevices ? Visibility.Visible : Visibility.Collapsed;
            CellDisk.Visibility = s.BarDisk ? Visibility.Visible : Visibility.Collapsed;
            CellNet.Visibility = s.BarNet ? Visibility.Visible : Visibility.Collapsed;
            CellPing.Visibility = s.BarPing ? Visibility.Visible : Visibility.Collapsed;
        }

        public void SavePosition()
        {
            Settings.Current.CompactX = Left;
            Settings.Current.CompactY = Top;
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

        void Open_Click(object sender, RoutedEventArgs e) => App.Instance.ShowMain();

        void Top_Click(object sender, RoutedEventArgs e)
        {
            Topmost = TopItem.IsChecked;
            Settings.Current.CompactTopmost = Topmost;
            Settings.Save();
        }

        void CloseBar_Click(object sender, RoutedEventArgs e) => App.Instance.CloseCompact();
        void Exit_Click(object sender, RoutedEventArgs e) => App.Instance.ExitApp();

        protected override void OnContextMenuOpening(System.Windows.Controls.ContextMenuEventArgs e)
        {
            TopItem.IsChecked = Topmost;
            GridItem.IsChecked = Placement.GridShown;
            base.OnContextMenuOpening(e);
        }
    }
}
