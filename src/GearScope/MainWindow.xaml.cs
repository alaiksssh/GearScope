using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Ellipse = System.Windows.Shapes.Ellipse;
using Path = System.IO.Path;

namespace GearScope
{
    public partial class MainWindow : Window
    {
        static readonly string[] BlockIds = { "cpu", "gpu", "ram", "devices", "disks", "media", "procs", "sensors", "system" };
        const double Gap = 10;

        readonly MainVM _vm;
        readonly Dictionary<string, FrameworkElement> _blocks = new Dictionary<string, FrameworkElement>();
        readonly Dictionary<string, Point> _defaults = new Dictionary<string, Point>();
        /// <summary>Target position of each block (the drawn one can be animating towards it).</summary>
        readonly Dictionary<string, Point> _pos = new Dictionary<string, Point>();
        FrameworkElement _drag;
        Point _dragStart, _origin;
        bool _dragging;
        int _z = 1;

        public MainWindow(MainVM vm)
        {
            InitializeComponent();
            VersionText.Text = "v" + Updater.Current;
            AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(Page_PreviewMouseWheel), true);
            _vm = vm;
            DataContext = vm;
            RestoreWindow();
            InitBoard();
            InitThemes();
            InitLanguages();
            LoadOptions();
            AdminBanner.Visibility = Elevation.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
            UpdateWelcome();
            ShowUpdate();
            SourceInitialized += (s, e) => ApplyDwm();
            StateChanged += OnStateChanged;
            IsVisibleChanged += (s, e) => App.Instance.UpdateMode();
            Closing += OnClosing;
            Theme.Changed += ApplyDwm;
            Loc.Changed += OnLanguageChanged;
            App.Engine.Ticked += OnTicked;
            Games.Changed += OnGamesChanged;
            GameOverlay.StateChanged += OnOverlayState;
        }

        void OnTicked()
        {
            if (SkinsPage.IsVisible) SpotifyStatus.Text = App.Engine.Spotify.Status;
            if (SettingsPage.IsVisible && (DateTime.UtcNow - _selfAt).TotalSeconds >= 2) RefreshSelf();
            if (GamesPage.IsVisible) UpdatePreview();
        }

        bool _releasing;

        /// <summary>Destroys the window for good (it is rebuilt on the next show), so a dashboard
        /// left in the tray costs no memory. Unhooks the static events that would keep it alive.</summary>
        public void Release()
        {
            Theme.Changed -= ApplyDwm;
            Loc.Changed -= OnLanguageChanged;
            App.Engine.Ticked -= OnTicked;
            Games.Changed -= OnGamesChanged;
            GameOverlay.StateChanged -= OnOverlayState;
            if (_lookSave != null && _lookSave.IsEnabled) { _lookSave.Stop(); Settings.Save(); }
            _releasing = true;
            Close();
        }

        void OnLanguageChanged()
        {
            foreach (var kv in _blocks) kv.Value.ContextMenu = BlockMenu(kv.Key);
            UpdateLockUi();
            RefreshHotkeys();
            RefreshWidgets();
            RefreshDiag();
            ShowUpdate();
            if (_dialog == DialogKind.WhatsNew) ShowNews(_newsIndex);
        }

        // ================= window =================
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void ApplyDwm()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int round = 2;   // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            int dark = Theme.IsLight ? 0 : 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            var c = (Color)Application.Current.Resources["C.Bg"];
            int border = c.R | (c.G << 8) | (c.B << 16);
            DwmSetWindowAttribute(hwnd, 34, ref border, 4);
        }

        void RestoreWindow()
        {
            var s = Settings.Current;
            // 1.1.7 put the pages in a column at the left: a window still at the old default size
            // (never resized) grows by that column, so the dashboard keeps its four columns.
            if (s.WinW == 1290 && s.WinH == 850) s.WinW = 1530;
            Width = Math.Max(MinWidth, s.WinW);
            Height = Math.Max(MinHeight, s.WinH);
            if (s.WinX.HasValue && s.WinY.HasValue && Widgets.OnScreen(s.WinX.Value, s.WinY.Value))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = s.WinX.Value;
                Top = s.WinY.Value;
            }
            else
            {
                Width = Math.Min(Width, SystemParameters.WorkArea.Width - 40);
                Height = Math.Min(Height, SystemParameters.WorkArea.Height - 40);
            }
            if (s.WinMax) WindowState = WindowState.Maximized;
        }

        public void SaveWindow()
        {
            var s = Settings.Current;
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (!r.IsEmpty && r.Width > 0) { s.WinX = r.Left; s.WinY = r.Top; s.WinW = r.Width; s.WinH = r.Height; }
            s.WinMax = WindowState == WindowState.Maximized;
            Settings.Save();
        }

        void OnStateChanged(object sender, EventArgs e)
        {
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            MaxBtn.Content = WindowState == WindowState.Maximized ? "" : "";
            if (WindowState != WindowState.Minimized) Settings.Current.WinMax = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Minimized && Settings.Current.MinimizeToTray) Hide();
            App.Instance.UpdateMode();
        }

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_releasing) return;
            e.Cancel = true;
            SaveWindow();
            if (Settings.Current.CloseToTray) App.Instance.HideMain();
            else App.Instance.ExitApp();
        }

        void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void Close_Click(object s, RoutedEventArgs e) => Close();
        void Compact_Click(object s, RoutedEventArgs e) => App.Instance.ToggleCompact();
        void Player_Click(object s, RoutedEventArgs e) => App.Instance.TogglePlayer();

        public void SelectPage(int i)
        {
            (i == 0 ? NavDash : i == 1 ? NavSkins : i == 3 ? NavGames : NavSettings).IsChecked = true;
        }

        void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (DashPage == null) return;
            DashPage.Visibility = NavDash.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SkinsPage.Visibility = NavSkins.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            GamesPage.Visibility = NavGames.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            DashTools.Visibility = DashPage.Visibility;
            if (NavGames.IsChecked == true) ShowGamesPage();
            if (NavSkins.IsChecked == true) RefreshWidgets();
            if (NavSettings.IsChecked == true) { RefreshDiag(); RefreshHotkeys(); }
            App.Instance.UpdateMode();
        }

        // ================= blocks: column grid, drag to swap, lock per block =================
        // All blocks are 250 high and 1 or 2 columns wide (300 / 610). They are packed in
        // order into as many columns as the window allows, each one in the highest free
        // place, so there is never an empty space. Dragging a block onto another swaps
        // their places; a locked block keeps its place.
        const double UnitW = 300, UnitH = 250;
        static readonly string[] DefaultOrder = { "cpu", "gpu", "ram", "devices", "disks", "media", "procs", "sensors", "system" };
        List<string> _order = new List<string>();
        readonly HashSet<string> _locked = new HashSet<string>();
        readonly Dictionary<string, Button> _lockBtns = new Dictionary<string, Button>();
        int _cols;
        DateTime _lastSwap;

        public HashSet<string> VisibleBlocks()
        {
            if (DashPage.Visibility != Visibility.Visible) return new HashSet<string>();
            return _blocks.Where(b => b.Value.Visibility == Visibility.Visible).Select(b => b.Key).ToHashSet();
        }

        void InitBoard()
        {
            foreach (var b in Board.Children.OfType<FrameworkElement>())
            {
                string id = (string)b.Tag;
                _blocks[id] = b;
                _pos[id] = new Point(0, 0);
                if (Settings.Current.Blocks.TryGetValue(id, out var st))
                    b.Visibility = st.Visible ? Visibility.Visible : Visibility.Collapsed;
                b.PreviewMouseLeftButtonDown += Block_Down;
                b.PreviewMouseMove += Block_Move;
                b.PreviewMouseLeftButtonUp += Block_Up;
                b.LostMouseCapture += (s, e) => EndDrag();
                b.ContextMenu = BlockMenu(id);
                AddLockButton(id, b);
            }
            var saved = Settings.Current.BlockOrder.Where(_blocks.ContainsKey).Distinct().ToList();
            _order = saved.Concat(DefaultOrder.Where(id => !saved.Contains(id))).ToList();
            foreach (var id in Settings.Current.LockedBlocks) if (_blocks.ContainsKey(id)) _locked.Add(id);
            foreach (var id in _blocks.Keys) UpdateBlockLock(id);
            LockBtn.IsChecked = Settings.Current.LayoutLocked;
            UpdateLockUi();
            DashPage.SizeChanged += (s, e) => { if (Columns() != _cols) Layout(true); };
            DashPage.ScrollChanged += (s, e) => { if (e.ViewportWidthChange != 0 && Columns() != _cols) Layout(true); };
            Layout(false);
        }

        /// <summary>Small lock in the block header: shown on hover, or always when locked.</summary>
        void AddLockButton(string id, FrameworkElement card)
        {
            var header = ((card as Border)?.Child as Panel)?.Children.OfType<DockPanel>().FirstOrDefault()?.Children.OfType<DockPanel>().FirstOrDefault();
            if (header == null) return;
            var btn = new Button { Style = (Style)FindResource("IconButton"), Width = 24, Height = 20, FontSize = 11, Margin = new Thickness(6, -2, -6, 0) };
            DockPanel.SetDock(btn, Dock.Right);
            btn.Click += (s, e) => ToggleBlockLock(id);
            header.Children.Insert(0, btn);
            _lockBtns[id] = btn;
            card.MouseEnter += (s, e) => UpdateBlockLock(id);
            card.MouseLeave += (s, e) => UpdateBlockLock(id);
        }

        void UpdateBlockLock(string id)
        {
            if (!_lockBtns.TryGetValue(id, out var btn)) return;
            bool locked = _locked.Contains(id);
            btn.Content = locked ? "" : "";
            btn.Foreground = locked ? Theme.Brush("Accent") : Theme.Brush("Dim");
            btn.ToolTip = Loc.T(locked ? "Tip.BlockLocked" : "Tip.BlockUnlocked");
            btn.Opacity = locked || _blocks[id].IsMouseOver ? 1 : 0;
            _blocks[id].Cursor = Settings.Current.LayoutLocked || locked ? null : Cursors.SizeAll;
        }

        void ToggleBlockLock(string id)
        {
            if (!_locked.Remove(id)) _locked.Add(id);
            UpdateBlockLock(id);
            SaveLayout();
        }

        int Columns()
        {
            // visible width inside the page padding (and the scrollbar)
            double w = DashPage.ViewportWidth > 0 ? DashPage.ViewportWidth : (DashPage.ActualWidth > 0 ? DashPage.ActualWidth : Width - 16 - 232) - 40;
            return Math.Max(2, (int)((w + Gap) / (UnitW + Gap)));
        }

        static int Span(FrameworkElement b) => b.Width > UnitW + 1 ? 2 : 1;

        /// <summary>Packs the visible blocks in order. "skip" (the block being dragged) keeps
        /// its slot in the packing but is not moved on screen (it follows the mouse).</summary>
        void Layout(bool animate, string skip = null)
        {
            _cols = Columns();
            var rows = new int[_cols];
            int maxRow = 0;
            foreach (var id in _order)
            {
                var b = _blocks[id];
                if (b.Visibility != Visibility.Visible) continue;
                int span = Math.Min(Span(b), _cols);
                int bestCol = 0, bestRow = int.MaxValue;
                for (int c = 0; c + span <= _cols; c++)
                {
                    int r = 0;
                    for (int k = c; k < c + span; k++) r = Math.Max(r, rows[k]);
                    if (r < bestRow) { bestRow = r; bestCol = c; }
                }
                for (int k = bestCol; k < bestCol + span; k++) rows[k] = bestRow + 1;
                maxRow = Math.Max(maxRow, bestRow + 1);
                _pos[id] = new Point(bestCol * (UnitW + Gap), bestRow * (UnitH + Gap));
                if (id != skip) Place(id, animate);
            }
            Board.Width = _cols * (UnitW + Gap) - Gap;
            Board.Height = Math.Max(0, maxRow * (UnitH + Gap) - Gap);
        }

        void Place(string id, bool animate)
        {
            var b = _blocks[id];
            var p = _pos[id];
            if (!animate)
            {
                b.BeginAnimation(Canvas.LeftProperty, null);
                b.BeginAnimation(Canvas.TopProperty, null);
                Canvas.SetLeft(b, p.X);
                Canvas.SetTop(b, p.Y);
                return;
            }
            if (Math.Abs(Canvas.GetLeft(b) - p.X) < 0.5 && Math.Abs(Canvas.GetTop(b) - p.Y) < 0.5) return;
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            b.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(p.X, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            b.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(p.Y, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        }

        void SaveLayout()
        {
            foreach (var kv in _blocks)
                Settings.Current.Blocks[kv.Key] = new BlockState { X = _pos[kv.Key].X, Y = _pos[kv.Key].Y, Visible = kv.Value.Visibility == Visibility.Visible };
            Settings.Current.BlockOrder = _order.ToList();
            Settings.Current.LockedBlocks = _locked.ToList();
            Settings.Save();
        }

        static bool IsInteractive(DependencyObject d, DependencyObject stop)
        {
            while (d != null && d != stop)
            {
                if (d is ButtonBase || d is ScrollBar || d is Thumb) return true;
                d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }

        void Block_Down(object sender, MouseButtonEventArgs e)
        {
            string id = (string)((FrameworkElement)sender).Tag;
            if (Settings.Current.LayoutLocked || _locked.Contains(id)) return;
            if (IsInteractive(e.OriginalSource as DependencyObject, (DependencyObject)sender)) return;
            _drag = (FrameworkElement)sender;
            _dragStart = e.GetPosition(Board);
            _origin = _pos[id];
            _dragging = false;
        }

        void Block_Move(object sender, MouseEventArgs e)
        {
            if (_drag == null || e.LeftButton != MouseButtonState.Pressed) return;
            var mouse = e.GetPosition(Board);
            var d = mouse - _dragStart;
            string id = (string)_drag.Tag;
            if (!_dragging)
            {
                if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
                _dragging = true;
                _drag.CaptureMouse();
                Panel.SetZIndex(_drag, ++_z);
                _drag.Opacity = 0.9;
                _drag.BeginAnimation(Canvas.LeftProperty, null);
                _drag.BeginAnimation(Canvas.TopProperty, null);
            }
            Canvas.SetLeft(_drag, _origin.X + d.X);
            Canvas.SetTop(_drag, _origin.Y + d.Y);

            // over another (unlocked) block: swap their places in the order
            string target = _order.FirstOrDefault(o => o != id && _blocks[o].Visibility == Visibility.Visible
                                                       && new Rect(_pos[o], new Size(_blocks[o].Width, _blocks[o].Height)).Contains(mouse));
            if (target == null || _locked.Contains(target) || (DateTime.UtcNow - _lastSwap).TotalMilliseconds < 300) return;
            _lastSwap = DateTime.UtcNow;
            int a = _order.IndexOf(id), b = _order.IndexOf(target);
            _order[a] = target;
            _order[b] = id;
            Layout(true, id);
        }

        void Block_Up(object sender, MouseButtonEventArgs e)
        {
            if (_dragging) e.Handled = true;
            EndDrag();
        }

        void EndDrag()
        {
            if (_drag == null) return;
            var b = _drag;
            _drag = null;
            if (!_dragging) return;
            _dragging = false;
            b.Opacity = 1;
            if (b.IsMouseCaptured) b.ReleaseMouseCapture();
            Layout(true);
            SaveLayout();
        }

        ContextMenu BlockMenu(string id)
        {
            var m = new ContextMenu();
            var lockOne = new MenuItem { Header = Loc.T("Menu.LockBlock"), IsCheckable = true };
            lockOne.Click += (s, e) => ToggleBlockLock(id);
            var hide = new MenuItem { Header = Loc.T("Menu.Hide") };
            hide.Click += (s, e) => SetBlockVisible(id, false);
            var lockAll = new MenuItem { Header = Loc.T("Menu.Lock"), IsCheckable = true };
            lockAll.Click += (s, e) => { Settings.Current.LayoutLocked = lockAll.IsChecked; LockBtn.IsChecked = lockAll.IsChecked; UpdateLockUi(); };
            var reset = new MenuItem { Header = Loc.T("Menu.Reset") };
            reset.Click += Reset_Click;
            m.Items.Add(lockOne);
            m.Items.Add(hide);
            m.Items.Add(new Separator());
            m.Items.Add(lockAll);
            m.Items.Add(reset);
            m.Opened += (s, e) => { lockOne.IsChecked = _locked.Contains(id); lockAll.IsChecked = Settings.Current.LayoutLocked; };
            return m;
        }

        void SetBlockVisible(string id, bool visible)
        {
            _blocks[id].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible) Place(id, false);
            Layout(true);
            SaveLayout();
            App.Instance.UpdateMode();
        }

        void UpdateLockUi()
        {
            bool locked = Settings.Current.LayoutLocked;
            LockBtn.Content = locked ? "" : "";
            LockBtn.ToolTip = Loc.T(locked ? "Tip.Locked" : "Tip.Unlocked");
            foreach (var id in _blocks.Keys) UpdateBlockLock(id);
            Settings.Save();
        }

        void Lock_Click(object sender, RoutedEventArgs e)
        {
            Settings.Current.LayoutLocked = LockBtn.IsChecked == true;
            UpdateLockUi();
        }

        void Blocks_Click(object sender, RoutedEventArgs e)
        {
            var m = new ContextMenu { PlacementTarget = BlocksBtn, Placement = PlacementMode.Bottom };
            foreach (var id in BlockIds)
            {
                var item = new MenuItem { Header = Loc.T("Name." + id), IsCheckable = true, IsChecked = _blocks[id].Visibility == Visibility.Visible, StaysOpenOnClick = true };
                item.Click += (s, a) => SetBlockVisible(id, item.IsChecked);
                m.Items.Add(item);
            }
            m.IsOpen = true;
        }

        void Reset_Click(object sender, RoutedEventArgs e)
        {
            _order = DefaultOrder.ToList();
            _locked.Clear();
            foreach (var kv in _blocks) { kv.Value.Visibility = Visibility.Visible; UpdateBlockLock(kv.Key); }
            Layout(true);
            SaveLayout();
            App.Instance.UpdateMode();
        }

        void Media_Click(object sender, RoutedEventArgs e) => App.Engine.MediaCommand((string)((FrameworkElement)sender).Tag);

        void Drive_Click(object sender, MouseButtonEventArgs e)
        {
            string letter = (string)((FrameworkElement)sender).Tag;
            try { Process.Start(new ProcessStartInfo("explorer.exe", letter + "\\") { UseShellExecute = false }); } catch { }
        }

        // ================= update and what's new =================
        // As in ClipShelf and FileDeck: a newer version shows in a window over the pages (what it brings,
        // the bar of its download, then "Install and restart"); closed, it waits in the status bar at the
        // bottom right. The same window shows what's new once after an update.
        enum DialogKind { None, Update, WhatsNew }
        DialogKind _dialog;
        int _newsIndex;
        bool _newsAfterUpdate;
        string _updateListKey;

        public bool DialogOpen => _dialog != DialogKind.None;

        /// <summary>Follows every change of the update: the status bar, and the window when it is open.</summary>
        public void ShowUpdate()
        {
            ShowUpdateStatus();
            if (_dialog == DialogKind.Update) RenderUpdate();
        }

        void ShowUpdateStatus()
        {
            var found = Updater.Found;
            var state = Updater.State;
            if (found == null || state == Updater.Stage.None)
            {
                StatusBar.Visibility = Visibility.Collapsed;
                return;
            }
            StatusBar.Visibility = Visibility.Visible;
            bool ready = state == Updater.Stage.Ready, downloading = state == Updater.Stage.Downloading;
            StatusText.Text = ready ? Loc.F("Up.StatusReady", found.Version)
                : downloading ? Loc.F(Updater.Waiting ? "Up.StatusWaiting" : "Up.StatusDownloading", found.Version)
                : Loc.F("Up.Available", found.Version);
            StatusTrack.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
            StatusPercent.Visibility = StatusTrack.Visibility;
            StatusDone.Width = new GridLength(Updater.Share, GridUnitType.Star);
            StatusLeft.Width = new GridLength(1 - Updater.Share, GridUnitType.Star);
            StatusPercent.Text = Loc.F("Up.Percent", Math.Round(Updater.Share * 100));
            StatusInstall.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        }

        void StatusOpen_Click(object sender, RoutedEventArgs e) => OpenUpdate();

        void StatusInstall_Click(object sender, RoutedEventArgs e) => App.Instance.InstallUpdate();

        /// <summary>
        /// Opens what waits for the dashboard, one window at a time: the news of the version just
        /// installed first, then a newer version found. Called when the dashboard shows and when its
        /// window closes.
        /// </summary>
        public void ShowPending()
        {
            if (DialogOpen || !IsVisible || WindowState == WindowState.Minimized) return;
            var news = News.Pending;
            if (news != null) OpenNews(news, true);
            else if (App.Instance.TakeAnnounce()) OpenUpdate();
        }

        void OpenDialog(DialogKind kind)
        {
            _dialog = kind;
            DialogLayer.Visibility = Visibility.Visible;
            NewsNav.Visibility = kind == DialogKind.WhatsNew ? Visibility.Visible : Visibility.Collapsed;
            DialogScroll.ScrollToTop();
        }

        void CloseDialog()
        {
            var was = _dialog;
            _dialog = DialogKind.None;
            DialogLayer.Visibility = Visibility.Collapsed;
            if (was == DialogKind.WhatsNew && _newsAfterUpdate)
            {
                _newsAfterUpdate = false;
                News.Seen();
            }
            Dispatcher.BeginInvoke(new Action(ShowPending), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>The window of the newer version.</summary>
        public void OpenUpdate()
        {
            if (Updater.Found == null || Updater.State == Updater.Stage.None) return;
            _updateListKey = null;
            OpenDialog(DialogKind.Update);
            RenderUpdate();
        }

        void RenderUpdate()
        {
            var found = Updater.Found;
            var state = Updater.State;
            if (found == null || state == Updater.Stage.None) { CloseDialog(); return; }
            bool ready = state == Updater.Stage.Ready, downloading = state == Updater.Stage.Downloading;
            bool offer = state == Updater.Stage.Offered || state == Updater.Stage.Failed;
            DialogGlyph.Text = "\uE72C";
            DialogTitle.Text = Loc.F(ready ? "Up.Ready" : "Up.Available", found.Version);
            var newer = Updater.Newer;
            // The day each version came out: under the title for one, by its number for several.
            DialogDate.Text = newer.Count == 1 ? Updater.LongDate(newer[0].Published, Loc.Current) : "";
            DialogDate.Visibility = DialogDate.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            // The list moves only with the versions or the language, not with each percent of the download.
            string key = string.Join(",", newer.Select(r => r.Version)) + "/" + Loc.Current;
            if (key != _updateListKey)
            {
                _updateListKey = key;
                DialogList.Children.Clear();
                var releases = newer.Select(r => (Release: r, Items: Updater.NewsOf(r.Notes, Loc.Current))).Where(r => r.Items.Count > 0).ToList();
                foreach (var (release, items) in releases)
                {
                    if (releases.Count > 1) DialogList.Children.Add(VersionHeading(release.Version, Updater.LongDate(release.Published, Loc.Current)));
                    foreach (string item in items) DialogList.Children.Add(NewsLine("\uE73E", item));
                }
                if (releases.Count == 0) DialogList.Children.Add(NewsLine("\uE73E", Loc.T("Up.NoNotes")));
            }
            DialogProgress.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
            DialogPercent.Text = Loc.F("Up.Progress", Math.Round(Updater.Share * 100));
            DialogDone.Width = new GridLength(Updater.Share, GridUnitType.Star);
            DialogLeft.Width = new GridLength(1 - Updater.Share, GridUnitType.Star);
            DialogNote.Visibility = Visibility.Visible;
            DialogNote.Text = state switch
            {
                Updater.Stage.Failed => Loc.T("Up.Failed"),
                Updater.Stage.Ready => Loc.T("Up.ReadyNote"),
                Updater.Stage.Offered => Loc.T("Up.OfferNote"),
                _ => Loc.T(Updater.Waiting ? "Up.WaitingNote" : "Up.DownloadingNote"),
            };
            DialogNote.SetResourceReference(TextBlock.ForegroundProperty, state == Updater.Stage.Failed ? "B.Low" : "B.Dim");
            DialogSecond.Visibility = Visibility.Visible;
            DialogSecond.Content = Loc.T(Updater.Waiting ? "Up.Cancel" : "Up.Later");
            // A failed download is offered again: "Download" starts it over.
            DialogMain.Content = Loc.T(offer ? "Up.Download" : Updater.Waiting ? "Up.Waiting" : "Up.Install");
            DialogMain.IsEnabled = !Updater.Waiting;
        }

        /// <summary>What's new in <paramref name="version"/>. After an update (<paramref name="afterUpdate"/>),
        /// a version without news is only marked as seen; from Settings, the newest news shows instead.</summary>
        public void OpenNews(Version version, bool afterUpdate)
        {
            int index = Array.FindIndex(News.All, n => n.Version == version);
            if (index < 0)
            {
                if (afterUpdate) { News.Seen(); ShowPending(); return; }
                index = 0;
            }
            _newsAfterUpdate = afterUpdate;
            OpenDialog(DialogKind.WhatsNew);
            ShowNews(index);
        }

        void ShowNews(int index)
        {
            if (index < 0 || index >= News.All.Length) return;
            _newsIndex = index;
            var entry = News.All[index];
            DialogGlyph.Text = "\uE789";
            DialogTitle.Text = Loc.F("News.Title", entry.Version);
            DialogDate.Text = Updater.LongDate(entry.Date, Loc.Current);
            DialogDate.Visibility = Visibility.Visible;
            DialogList.Children.Clear();
            foreach (var item in entry.Items) DialogList.Children.Add(NewsLine(item.Glyph, item.Text));
            DialogProgress.Visibility = Visibility.Collapsed;
            DialogNote.Visibility = Visibility.Collapsed;
            DialogSecond.Visibility = Visibility.Collapsed;
            DialogMain.Content = Loc.T("News.Ok");
            DialogMain.IsEnabled = true;
            NewsOlder.IsEnabled = index < News.All.Length - 1;
            NewsNewer.IsEnabled = index > 0;
            NewsOlder.Opacity = NewsOlder.IsEnabled ? 1 : 0.35;
            NewsNewer.Opacity = NewsNewer.IsEnabled ? 1 : 0.35;
            NewsWhere.Text = Loc.F("News.Page", News.All.Length - index, News.All.Length);
            DialogScroll.ScrollToTop();
        }

        /// <summary>Test mode (--snapshot): closes the window without marking anything as seen.</summary>
        public void CloseForTests()
        {
            _dialog = DialogKind.None;
            DialogLayer.Visibility = Visibility.Collapsed;
        }

        void NewsOlder_Click(object sender, RoutedEventArgs e) => ShowNews(_newsIndex + 1);
        void NewsNewer_Click(object sender, RoutedEventArgs e) => ShowNews(_newsIndex - 1);
        void NewsOpen_Click(object sender, RoutedEventArgs e) => OpenNews(Updater.Current, false);

        /// <summary>One line of news: its symbol in the main colour, then its text.</summary>
        FrameworkElement NewsLine(string glyph, string text)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var symbol = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 15, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 12, 0) };
            symbol.SetResourceReference(TextBlock.ForegroundProperty, "B.Accent");
            var words = new TextBlock { Text = text, Style = (Style)FindResource("Body"), FontSize = 13, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
            DockPanel.SetDock(symbol, Dock.Left);
            row.Children.Add(symbol);
            row.Children.Add(words);
            return row;
        }

        /// <summary>Several versions skipped: the number of each above its news, with its day.</summary>
        FrameworkElement VersionHeading(Version version, string day)
        {
            var heading = new TextBlock { Style = (Style)FindResource("Dim"), FontSize = 13, Margin = new Thickness(0, DialogList.Children.Count == 0 ? 0 : 6, 0, 8) };
            heading.Inlines.Add(new System.Windows.Documents.Run(Loc.F("Up.VersionNotes", version)) { FontWeight = FontWeights.SemiBold });
            if (day.Length > 0) heading.Inlines.Add(new System.Windows.Documents.Run("   " + day));
            return heading;
        }

        void DialogMain_Click(object sender, RoutedEventArgs e)
        {
            if (_dialog == DialogKind.WhatsNew) CloseDialog();
            else if (Updater.State == Updater.Stage.Offered || Updater.State == Updater.Stage.Failed) Updater.Download();
            else App.Instance.InstallUpdate();
        }

        void DialogSecond_Click(object sender, RoutedEventArgs e)
        {
            if (_dialog == DialogKind.Update && Updater.Waiting) Updater.StopWaiting();
            else CloseDialog();
        }

        /// <summary>Esc closes the window, Enter is its main button, the arrows go through the news.</summary>
        bool DialogKey(KeyEventArgs e)
        {
            if (!DialogOpen) return false;
            switch (e.Key)
            {
                case Key.Escape: CloseDialog(); break;
                case Key.Enter: if (DialogMain.IsEnabled) DialogMain_Click(DialogMain, e); break;
                case Key.Left when _dialog == DialogKind.WhatsNew: ShowNews(_newsIndex + 1); break;
                case Key.Right when _dialog == DialogKind.WhatsNew: ShowNews(_newsIndex - 1); break;
                default: return false;
            }
            e.Handled = true;
            return true;
        }

        void UpdateWelcome()
        {
            bool show = !Settings.Current.WelcomeDismissed && !Settings.Current.CompactOpen && !Settings.Current.PlayerOpen;
            WelcomeBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        void Welcome_Close(object sender, RoutedEventArgs e)
        {
            Settings.Current.WelcomeDismissed = true;
            Settings.Save();
            UpdateWelcome();
        }

        void Welcome_Open(object sender, RoutedEventArgs e) => NavSkins.IsChecked = true;

        /// <summary>Registers the admin task (one UAC prompt), then restarts elevated through it.</summary>
        void Elevate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var psi = new ProcessStartInfo(Paths.Exe, "--register-task --autostart") { UseShellExecute = true, Verb = "runas" };
                using var p = Process.Start(psi);
                p.WaitForExit(30000);
                if (p.ExitCode != 0) return;
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & schtasks /run /tn \"" + Elevation.TaskName + "\"")
                { CreateNoWindow = true, UseShellExecute = false });
                App.Instance.ExitApp();
            }
            catch (System.ComponentModel.Win32Exception) { /* UAC refused */ }
            catch (Exception ex) { Log.Error("elevate", ex); }
        }

        // ================= settings =================
        void InitLanguages()
        {
            foreach (var (code, name) in Loc.Languages)
            {
                var rb = new RadioButton
                {
                    Style = (Style)FindResource("Nav"), Content = name, GroupName = "lang", IsChecked = code == Loc.Current,
                    BorderBrush = Brushes.Transparent
                };
                rb.Checked += (s, e) =>
                {
                    Settings.Current.Language = code;
                    Settings.Save();
                    Loc.Apply(code);
                };
                LangPanel.Children.Add(rb);
            }
        }

        /// <summary>A background, then a main colour, as in ClipShelf and FileDeck. Each card is drawn in
        /// its background with the colour chosen; built again after each choice.</summary>
        void InitThemes()
        {
            ThemePanel.Children.Clear();
            foreach (var id in Theme.Bases)
            {
                bool auto = id == Theme.Auto;
                // "Auto": half dark, half light, as Windows switches between them.
                string dark = auto ? Theme.Shown(id, false) : id, light = auto ? Theme.Shown(id, true) : id;
                var back = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
                back.GradientStops.Add(new GradientStop(Theme.Swatch(dark, "Surface"), 0));
                back.GradientStops.Add(new GradientStop(Theme.Swatch(dark, "Surface"), 0.5));
                back.GradientStops.Add(new GradientStop(Theme.Swatch(light, "Surface"), 0.5));
                back.GradientStops.Add(new GradientStop(Theme.Swatch(light, "Surface"), 1));
                var grid = new Grid();
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
                grid.RowDefinitions.Add(new RowDefinition());
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
                if (auto)
                {
                    grid.Children.Add(new TextBlock { Text = "\uE708", Style = (Style)FindResource("Glyph"), FontSize = 14, Foreground = new SolidColorBrush(Theme.AccentSwatch(dark, Theme.Accent)), HorizontalAlignment = HorizontalAlignment.Left });
                    grid.Children.Add(new TextBlock { Text = "\uE706", Style = (Style)FindResource("Glyph"), FontSize = 14, Foreground = new SolidColorBrush(Theme.Swatch(light, "Warn")), HorizontalAlignment = HorizontalAlignment.Right });
                }
                else
                {
                    // The colours of its graphs.
                    var dots = new StackPanel { Orientation = Orientation.Horizontal };
                    foreach (var key in new[] { "Cpu", "Gpu", "Ram", "Net", "Disk" })
                        dots.Children.Add(new Ellipse { Width = 12, Height = 12, Margin = new Thickness(0, 0, 5, 0), Fill = new SolidColorBrush(Theme.Swatch(id, key)), VerticalAlignment = VerticalAlignment.Top });
                    grid.Children.Add(dots);
                }
                var name = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = new SolidColorBrush(Theme.Swatch(dark, "Text")), VerticalAlignment = VerticalAlignment.Center };
                name.SetResourceReference(TextBlock.TextProperty, "L.Th." + id);
                Grid.SetRow(name, 1);
                grid.Children.Add(name);
                // The main colour on this background.
                var bar = new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Theme.AccentSwatch(dark, Theme.Accent)) };
                Grid.SetRow(bar, 2);
                grid.Children.Add(bar);
                var card = new Border
                {
                    Width = 118, Height = 76, CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 14, 10),
                    Background = back, BorderBrush = new SolidColorBrush(Theme.Swatch(dark, "Border")), BorderThickness = new Thickness(1),
                    Child = grid
                };
                var rb = new RadioButton { Style = (Style)FindResource("ThemeCard"), Content = card, GroupName = "theme", IsChecked = id == Theme.Selected, Tag = id };
                if (auto) rb.SetResourceReference(ToolTipProperty, "L.Theme.AutoTip");
                rb.Checked += (s, e) => PickTheme(id, Theme.Accent);
                ThemePanel.Children.Add(rb);
            }

            AccentPanel.Children.Clear();
            foreach (var accent in Theme.Accents)
            {
                var dot = new Ellipse { Fill = new SolidColorBrush(Theme.AccentSwatch(Theme.Selected, accent)) };
                var rb = new RadioButton { Style = (Style)FindResource("AccentDot"), Content = dot, GroupName = "accent", IsChecked = accent == Theme.Accent, Tag = accent };
                rb.SetResourceReference(ToolTipProperty, "L.Ac." + accent);
                rb.Checked += (s, e) => PickTheme(Theme.Selected, accent);
                AccentPanel.Children.Add(rb);
            }
        }

        /// <summary>For snapshots: the theme cards drawn again after a theme set from code.</summary>
        public void RebuildThemes() => InitThemes();

        void PickTheme(string theme, string accent)
        {
            if (theme == Theme.Selected && accent == Theme.Accent) return;
            Theme.Apply(theme, accent);
            Settings.Current.Theme = Theme.Selected;
            Settings.Current.Accent = Theme.Accent;
            Settings.Save();
            // The previews show the new colour on each background: drawn again once this click is over.
            Dispatcher.BeginInvoke(new Action(InitThemes));
        }

        void LoadOptions()
        {
            var s = Settings.Current;
            StartTrayChk.IsChecked = s.StartInTray;
            CloseTrayChk.IsChecked = s.CloseToTray;
            MinTrayChk.IsChecked = s.MinimizeToTray;
            GameChk.IsChecked = s.GameMode;
            HideFsChk.IsChecked = s.HideFullscreen;
            NotifyFullChk.IsChecked = s.NotifyFull;
            GpuChk.IsChecked = s.GpuRender;
            foreach (int sec in new[] { 1, 2, 5 })
            {
                var rb = new RadioButton
                {
                    Style = (Style)FindResource("Nav"), Content = sec + " s", GroupName = "refresh", IsChecked = s.Refresh == sec,
                    BorderBrush = Brushes.Transparent
                };
                rb.Checked += (o, a) => { Settings.Current.Refresh = sec; Settings.Save(); App.Engine?.Wake(); };
                RefreshPanel.Children.Add(rb);
            }
            RefreshHotkeys();
            Task.Run(() =>
            {
                bool auto = Elevation.TaskExists(Elevation.AutoTaskName);
                Dispatcher.BeginInvoke(new Action(() => AutoStartChk.IsChecked = auto));
            });
        }

        void Option_Click(object sender, RoutedEventArgs e)
        {
            var s = Settings.Current;
            s.StartInTray = StartTrayChk.IsChecked == true;
            s.CloseToTray = CloseTrayChk.IsChecked == true;
            s.MinimizeToTray = MinTrayChk.IsChecked == true;
            s.GameMode = GameChk.IsChecked == true;
            s.HideFullscreen = HideFsChk.IsChecked == true;
            s.NotifyFull = NotifyFullChk.IsChecked == true;
            s.GpuRender = GpuChk.IsChecked == true;
            Settings.Save();
            App.Instance.UpdateMode();
        }

        void AutoStart_Click(object sender, RoutedEventArgs e)
        {
            bool on = AutoStartChk.IsChecked == true;
            bool ok;
            if (Elevation.IsAdmin) ok = Elevation.SetAutostart(on);
            else
            {
                try
                {
                    var psi = new ProcessStartInfo(Paths.Exe, "--register-task" + (on ? " --autostart" : "")) { UseShellExecute = true, Verb = "runas" };
                    using var p = Process.Start(psi);
                    p.WaitForExit(30000);
                    ok = p.ExitCode == 0;
                }
                catch { ok = false; }
            }
            if (!ok) AutoStartChk.IsChecked = !on;
        }

        DateTime _selfAt;

        /// <summary>"GearScope itself: CPU 0.3 %  ·  RAM 85 MB", live while the settings page is open.</summary>
        void RefreshSelf()
        {
            _selfAt = DateTime.UtcNow;
            double cpu = Monitoring.SelfUsage.Cpu();
            long mem = Monitoring.SelfUsage.Memory();
            SelfText.Text = Loc.F("D.Self", cpu < 0 ? "..." : cpu.ToString(cpu < 10 ? "0.0" : "0") + " %", Fmt.Bytes(mem));
        }

        void RefreshDiag()
        {
            RefreshSelf();
            bool pawn = false;
            try { using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO"); pawn = k != null; } catch { }
            string hsc = Monitoring.HeadsetControlReader.Status;
            DiagText.Text =
                Loc.F("D.Access", Loc.T(Elevation.IsAdmin ? "D.Full" : "D.Limited")) + "\n" +
                Loc.F("D.Pawn", Loc.T(pawn ? "D.Installed" : "D.NotInstalled")) + "\n" +
                Loc.F("D.GHub", App.Engine.Devices.GHubStatus) + "\n" +
                Loc.F("D.Hsc", string.IsNullOrEmpty(hsc) ? "-" : hsc) + "\n" +
                Loc.F("D.Spotify", App.Engine.Spotify.Status) + "\n" +
                Loc.F("D.Data", Paths.DataDir);
            ElevateBtn.Visibility = Elevation.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
            UninstallCard.Visibility = Uninstaller.UninstallerExe != null ? Visibility.Visible : Visibility.Collapsed;
        }

        void Dump_Click(object sender, RoutedEventArgs e)
        {
            string file = Path.Combine(Paths.DataDir, "sensors.txt");
            Task.Run(() =>
            {
                try
                {
                    using var p = Process.Start(new ProcessStartInfo(Paths.Exe, "--dump-sensors \"" + file + "\"") { UseShellExecute = false, CreateNoWindow = true });
                    p.WaitForExit(60000);
                    Process.Start(new ProcessStartInfo("notepad.exe", "\"" + file + "\"") { UseShellExecute = true });
                }
                catch (Exception ex) { Log.Error("dump", ex); }
            });
        }

        /// <summary>Starts the uninstaller (it asks for confirmation), then quits so its files can go.</summary>
        void Uninstall_Click(object sender, RoutedEventArgs e)
        {
            string exe = Uninstaller.UninstallerExe;
            if (exe == null) return;
            try
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                App.Instance.ExitApp();
            }
            catch (System.ComponentModel.Win32Exception) { }
        }

        void DataFolder_Click(object sender, RoutedEventArgs e) =>
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Paths.DataDir + "\"") { UseShellExecute = false });

        // ================= widgets =================
        public void RefreshWidgets()
        {
            if (BarToggleBtn == null) return;
            var s = Settings.Current;
            bool bar = App.Instance.CompactVisible, player = App.Instance.PlayerVisible;
            BarToggleBtn.Content = Loc.T(bar ? "Btn.Hide" : "Btn.Show");
            BarToggleBtn.Style = (Style)FindResource(bar ? "Secondary" : "Primary");
            PlayerToggleBtn.Content = Loc.T(player ? "Btn.Hide" : "Btn.Show");
            PlayerToggleBtn.Style = (Style)FindResource(player ? "Secondary" : "Primary");
            BarTopChk.IsChecked = s.CompactTopmost;
            PlayerTopChk.IsChecked = s.PlayerTopmost;
            CoverColorChk.IsChecked = s.UseCoverColor;
            CellCpuChk.IsChecked = s.BarCpu; CellGpuChk.IsChecked = s.BarGpu; CellRamChk.IsChecked = s.BarRam;
            CellDevChk.IsChecked = s.BarDevices; CellDiskChk.IsChecked = s.BarDisk; CellNetChk.IsChecked = s.BarNet;
            CellPingChk.IsChecked = s.BarPing;
            _loadingLook = true;
            BarScaleSl.Value = Math.Round(s.CompactScale * 100);
            BarOpacitySl.Value = Math.Round(s.CompactOpacity * 100);
            PlayerScaleSl.Value = Math.Round(s.PlayerScale * 100);
            PlayerOpacitySl.Value = Math.Round(s.PlayerOpacity * 100);
            _loadingLook = false;
            UpdateLookText();
            var sp = App.Engine?.Spotify;
            if (sp != null)
            {
                SpotifyStatus.Text = sp.Status;
                SpotifyBtn.Content = Loc.T(sp.Connected ? "Btn.Disconnect" : "Btn.Connect");
                if (sp.Connected) SpotifySetup.Visibility = Visibility.Collapsed;
            }
            UpdateWelcome();
        }

        void BarToggle_Click(object sender, RoutedEventArgs e) => App.Instance.ToggleCompact();
        void PlayerToggle_Click(object sender, RoutedEventArgs e) => App.Instance.TogglePlayer();

        void WidgetOpt_Click(object sender, RoutedEventArgs e)
        {
            var s = Settings.Current;
            s.CompactTopmost = BarTopChk.IsChecked == true;
            s.PlayerTopmost = PlayerTopChk.IsChecked == true;
            s.UseCoverColor = CoverColorChk.IsChecked == true;
            s.BarCpu = CellCpuChk.IsChecked == true; s.BarGpu = CellGpuChk.IsChecked == true; s.BarRam = CellRamChk.IsChecked == true;
            s.BarDevices = CellDevChk.IsChecked == true; s.BarDisk = CellDiskChk.IsChecked == true; s.BarNet = CellNetChk.IsChecked == true;
            s.BarPing = CellPingChk.IsChecked == true;
            Settings.Save();
            App.Engine?.Wake();
            foreach (var w in Application.Current.Windows.OfType<CompactWindow>()) { w.Topmost = s.CompactTopmost; w.ApplyCells(); }
            foreach (var w in Application.Current.Windows.OfType<PlayerWindow>()) w.Topmost = s.PlayerTopmost;
            _vm.Media.UpdateAccent();
        }

        bool _loadingLook;

        void UpdateLookText()
        {
            BarScaleTxt.Text = Math.Round(BarScaleSl.Value) + " %";
            BarOpacityTxt.Text = Math.Round(BarOpacitySl.Value) + " %";
            PlayerScaleTxt.Text = Math.Round(PlayerScaleSl.Value) + " %";
            PlayerOpacityTxt.Text = Math.Round(PlayerOpacitySl.Value) + " %";
        }

        /// <summary>Size / opacity sliders: applied live to the widgets.</summary>
        void Look_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loadingLook || !IsLoaded) return;
            var s = Settings.Current;
            s.CompactScale = BarScaleSl.Value / 100;
            s.CompactOpacity = BarOpacitySl.Value / 100;
            s.PlayerScale = PlayerScaleSl.Value / 100;
            s.PlayerOpacity = PlayerOpacitySl.Value / 100;
            UpdateLookText();
            foreach (var w in Application.Current.Windows.OfType<CompactWindow>()) w.ApplyLook();
            foreach (var w in Application.Current.Windows.OfType<PlayerWindow>()) w.ApplyLook();
            _lookSave ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(600), System.Windows.Threading.DispatcherPriority.Background,
                (o, a) => { _lookSave.Stop(); Settings.Save(); }, Dispatcher);
            _lookSave.Stop();
            _lookSave.Start();
        }
        System.Windows.Threading.DispatcherTimer _lookSave;

        /// <summary>A list inside a block keeps the wheel only while it can still scroll;
        /// at its top or bottom the page scrolls instead (WPF would swallow the wheel).</summary>
        void Page_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled) return;
            ScrollViewer inner = null;
            bool inPage = false;   // false for a drop-down list (its own popup): leave it alone
            for (var d = e.OriginalSource as DependencyObject; d != null;
                 d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (d == DashPage || d == SkinsPage || d == SettingsPage || d == GamesPage) { inPage = true; break; }
                if (d is ScrollViewer sv && inner == null) inner = sv;
            }
            if (inner == null || !inPage) return;
            bool canScroll = e.Delta < 0 ? inner.VerticalOffset < inner.ScrollableHeight - 0.5 : inner.VerticalOffset > 0.5;
            if (canScroll) return;
            var page = DashPage.IsVisible ? DashPage : SkinsPage.IsVisible ? SkinsPage : SettingsPage.IsVisible ? SettingsPage : GamesPage.IsVisible ? GamesPage : null;
            if (page == null) return;
            e.Handled = true;
            page.ScrollToVerticalOffset(page.VerticalOffset - e.Delta / 120.0 * 48);
        }

        // ================= keyboard shortcuts =================
        int _hkCapture;

        void RefreshHotkeys()
        {
            if (HkWidgetsBtn == null) return;
            string Show(string k) => string.IsNullOrEmpty(k) ? Loc.T("Hk.None") : k;
            HkWidgetsBtn.Content = _hkCapture == Hotkeys.Widgets ? Loc.T("Hk.Press") : Show(Settings.Current.HotkeyWidgets);
            HkAppBtn.Content = _hkCapture == Hotkeys.App ? Loc.T("Hk.Press") : Show(Settings.Current.HotkeyApp);
            HkOverlayBtn.Content = _hkCapture == Hotkeys.Overlay ? Loc.T("Hk.Press") : Show(Settings.Current.HotkeyOverlay);
            var taken = App.Instance.HotkeyFailed;
            if (_hkCapture == 0 && taken.Count > 0)
            {
                HkStatus.Text = string.Join(Environment.NewLine, taken.Select(id => Loc.F("Hk.Taken", HotkeyOf(id))));
                HkStatus.Visibility = Visibility.Visible;
            }
        }

        static string HotkeyOf(int id) =>
            id == Hotkeys.Widgets ? Settings.Current.HotkeyWidgets : id == Hotkeys.App ? Settings.Current.HotkeyApp : Settings.Current.HotkeyOverlay;

        static void SetHotkeyOf(int id, string combo)
        {
            if (id == Hotkeys.Widgets) Settings.Current.HotkeyWidgets = combo;
            else if (id == Hotkeys.App) Settings.Current.HotkeyApp = combo;
            else Settings.Current.HotkeyOverlay = combo;
        }

        void Hotkey_Click(object sender, RoutedEventArgs e)
        {
            int id = int.Parse((string)((FrameworkElement)sender).Tag);
            if (_hkCapture == id) { EndHotkeyCapture(null); return; }
            if (_hkCapture != 0) EndHotkeyCapture(null);
            _hkCapture = id;
            Hotkeys.Suspend(id);
            HkStatus.Visibility = Visibility.Collapsed;
            RefreshHotkeys();
        }

        /// <summary>combo: new shortcut, "" = none, null = keep the old one.</summary>
        void EndHotkeyCapture(string combo)
        {
            int id = _hkCapture;
            _hkCapture = 0;
            if (id == 0) return;
            var s = Settings.Current;
            string old = HotkeyOf(id);
            if (combo != null) SetHotkeyOf(id, combo);
            var failed = App.Instance.ApplyHotkeys();
            if (failed.Contains(id) && combo != null && combo.Length > 0)
            {
                HkStatus.Text = Loc.F("Hk.Taken", combo);
                HkStatus.Visibility = Visibility.Visible;
                SetHotkeyOf(id, old);
                App.Instance.ApplyHotkeys();
            }
            Settings.Save();
            RefreshHotkeys();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (_hkCapture == 0 && DialogKey(e)) return;
            if (_hkCapture == 0) { base.OnPreviewKeyDown(e); return; }
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftShift
                || key == Key.RightShift || key == Key.LWin || key == Key.RWin || key == Key.ImeProcessed || key == Key.DeadCharProcessed) return;
            var mods = Keyboard.Modifiers;
            if ((Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin))) mods |= ModifierKeys.Windows;
            if (mods == ModifierKeys.None)
            {
                if (key == Key.Escape) { EndHotkeyCapture(null); return; }
                if (key == Key.Delete || key == Key.Back) { EndHotkeyCapture(""); return; }
                HkStatus.Text = Loc.T("Hk.NeedMod");
                HkStatus.Visibility = Visibility.Visible;
                return;
            }
            HkStatus.Visibility = Visibility.Collapsed;
            EndHotkeyCapture(Hotkeys.Format(mods, key));
        }

        // ================= battery history =================
        void Device_Click(object sender, MouseButtonEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is DeviceVM d) new BatteryWindow(d) { Owner = this }.Show();
        }

        void SpotifyBtn_Click(object sender, RoutedEventArgs e)
        {
            var sp = App.Engine.Spotify;
            if (sp.Connected) { sp.Disconnect(); RefreshWidgets(); return; }
            SpotifySetup.Visibility = SpotifySetup.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }

        void SpotifyDashboard_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(Monitoring.SpotifyService.Redirect); } catch { }
            Elevation.OpenUrl("https://developer.spotify.com/dashboard");
        }

        async void SpotifyConnect_Click(object sender, RoutedEventArgs e)
        {
            var sp = App.Engine.Spotify;
            string err = await sp.Connect(ClientIdBox.Text, t => Dispatcher.BeginInvoke(new Action(() => SpotifyStatus.Text = t)));
            if (err != null) SpotifyStatus.Text = err;
            else { Activate(); RefreshWidgets(); }
        }
    }
}
