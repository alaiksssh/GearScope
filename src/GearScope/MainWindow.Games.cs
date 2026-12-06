using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GearScope
{
    /// <summary>Games page: the overlay editor (default profile or one game's), its live preview
    /// and the games list (played or installed).</summary>
    public partial class MainWindow
    {
        GameEntry _ovTarget;          // null: the default overlay is edited
        bool _ovLoading, _ovBuilt;
        OverlayView _preview;
        string _ovSel = "fps";        // value selected in the list
        readonly Dictionary<string, Border> _ovRows = new Dictionary<string, Border>();
        static bool _scanned;
        static readonly Dictionary<string, ImageSource> Icons = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        static readonly Random Rnd = new Random();

        OverlayProfile EditProfile => (_ovTarget?.Profile ?? Settings.Current.Overlay).Normalize();
        OverlayItem SelItem => EditProfile.Entries.FirstOrDefault(e => e.Id == _ovSel) ?? EditProfile.Entries[0];

        void ShowGamesPage()
        {
            if (_ovTarget != null && (_ovTarget.Profile == null || _ovTarget.Hidden)) _ovTarget = null;
            BuildEditor();
            RebuildGames();
            if (!_scanned) Scan_Click(null, null);
        }

        // ================= overlay editor =================
        void BuildEditor()
        {
            _ovLoading = true;
            var p = EditProfile;
            OvTitle.Text = _ovTarget == null ? Loc.T("G.Default") : Loc.F("G.For", _ovTarget.Name);
            OvBackBtn.Visibility = _ovTarget == null ? Visibility.Collapsed : Visibility.Visible;
            OvEnabledChk.IsChecked = Settings.Current.OverlayEnabled;
            BuildItemList();
            Radios(OvCornerPanel, "ovcorner", new[] { ("tl", "G.TL"), ("tr", "G.TR"), ("bl", "G.BL"), ("br", "G.BR") }, p.Corner,
                v => { EditProfile.Corner = v; OverlayEdited(); });
            Radios(OvLayoutPanel, "ovlayout", new[] { ("col", "G.Column"), ("line", "G.Line") }, p.Horizontal ? "line" : "col",
                v => { EditProfile.Horizontal = v == "line"; OverlayEdited(); });
            OvScaleSl.Value = Math.Round(p.Scale * 100);
            OvOpacitySl.Value = Math.Round(p.Opacity * 100);
            OvScaleTxt.Text = OvScaleSl.Value + " %";
            OvOpacityTxt.Text = OvOpacitySl.Value + " %";
            _ovLoading = false;
            _ovBuilt = true;
            SelectItem(_ovSel);
            RefreshOverlayState();
            BuildPreview();
        }

        /// <summary>Every value in display order: line tag, name, what it means, switch.</summary>
        void BuildItemList()
        {
            OvItemsPanel.Children.Clear();
            _ovRows.Clear();
            foreach (var e in EditProfile.Entries)
            {
                var def = GameOverlay.Find(e.Id);
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var tag = new TextBlock
                {
                    Text = string.IsNullOrEmpty(e.Group ?? def.Group) ? "-" : (e.Group ?? def.Group), FontSize = 11, FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Theme.Swatch("Default", e.Color ?? def.Color)), Margin = new Thickness(0, 2, 8, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var text = new StackPanel();
                var name = new TextBlock { Style = (Style)FindResource("Strong"), FontSize = 13 };
                name.SetResourceReference(TextBlock.TextProperty, "L.Ov." + e.Id);
                var desc = new TextBlock { Style = (Style)FindResource("Dim"), FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Margin = new Thickness(0, 2, 0, 0) };
                desc.SetResourceReference(TextBlock.TextProperty, "L.OvS." + e.Id);
                text.Children.Add(name);
                text.Children.Add(desc);
                Grid.SetColumn(text, 1);
                var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = e.On, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                string id = e.Id;
                sw.Click += (s, a) =>
                {
                    var item = EditProfile.Entries.First(x => x.Id == id);
                    item.On = sw.IsChecked == true;
                    SelectItem(id);
                    OverlayEdited();
                };
                Grid.SetColumn(sw, 2);
                grid.Children.Add(tag);
                grid.Children.Add(text);
                grid.Children.Add(sw);
                var row = new Border { Child = grid, Padding = new Thickness(10, 8, 8, 8), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
                row.MouseLeftButtonUp += (s, a) => { if (!(a.OriginalSource is DependencyObject d && IsInside(d, sw))) SelectItem(id); };
                _ovRows[id] = row;
                OvItemsPanel.Children.Add(row);
            }
        }

        static bool IsInside(DependencyObject d, DependencyObject parent)
        {
            for (; d != null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d == parent) return true;
            return false;
        }

        /// <summary>Shows the settings of one value on the right.</summary>
        void SelectItem(string id)
        {
            _ovSel = id;
            foreach (var kv in _ovRows) kv.Value.Background = kv.Key == id ? Theme.Brush("Hover") : Brushes.Transparent;
            var e = SelItem;
            var def = GameOverlay.Find(e.Id);
            _ovLoading = true;
            OvPropTitle.SetResourceReference(TextBlock.TextProperty, "L.Ov." + e.Id);
            OvPropDesc.SetResourceReference(TextBlock.TextProperty, "L.OvD." + e.Id);
            OvGroupBox.Text = e.Group ?? def.Group;
            Radios(OvModePanel, "ovmode", new[] { ("text", "G.MText"), ("graph", "G.MGraph"), ("both", "G.MBoth") }, e.Mode,
                v => { SelItem.Mode = v; OverlayEdited(); });
            OvColorPanel.Children.Clear();
            foreach (var key in GameOverlay.Colors)
            {
                bool cur = (e.Color ?? def.Color) == key;
                var dot = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 8, 6), Cursor = System.Windows.Input.Cursors.Hand,
                    Background = new SolidColorBrush(Theme.Swatch("Default", key)),
                    BorderBrush = cur ? Theme.Brush("Text") : Brushes.Transparent, BorderThickness = new Thickness(2), ToolTip = key
                };
                string k = key;
                dot.MouseLeftButtonUp += (s, a) =>
                {
                    var it = SelItem;
                    it.Color = k == GameOverlay.Find(it.Id).Color ? null : k;
                    BuildItemList();
                    SelectItem(it.Id);
                    OverlayEdited();
                };
                OvColorPanel.Children.Add(dot);
            }
            OvAlarmBox.Text = e.Alarm.HasValue ? e.Alarm.Value.ToString("0.##") : "";
            OvAlarmUnit.Text = def.Unit.Trim().Length > 0 ? def.Unit.Trim() : def.Frames ? "FPS" : "";
            bool noAlarm = def.Id == "clock" || def.Id == "session";
            OvAlarmBox.IsEnabled = !noAlarm;
            OvAlarmDesc.Text = noAlarm ? Loc.T("G.AlarmNone") : Loc.T(def.AlarmBelow ? "G.AlarmBelow" : "G.AlarmAbove");
            _ovLoading = false;
        }

        void OvGroup_Changed(object sender, TextChangedEventArgs e)
        {
            if (!_ovBuilt || _ovLoading) return;
            var it = SelItem;
            var def = GameOverlay.Find(it.Id);
            string g = OvGroupBox.Text.Trim();
            it.Group = g == def.Group ? null : g;
            if (_ovRows.TryGetValue(it.Id, out var row) && ((Grid)row.Child).Children[0] is TextBlock tag) tag.Text = g.Length == 0 ? "-" : g;
            OverlayEdited(true);
        }

        void OvAlarm_Changed(object sender, TextChangedEventArgs e)
        {
            if (!_ovBuilt || _ovLoading) return;
            string t = OvAlarmBox.Text.Trim().Replace(',', '.');
            var it = SelItem;
            if (t.Length == 0) it.Alarm = null;
            else if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)) it.Alarm = v;
            else return;
            OverlayEdited(true);
        }

        void OvUp_Click(object sender, RoutedEventArgs e) => MoveItem(-1);
        void OvDown_Click(object sender, RoutedEventArgs e) => MoveItem(1);

        void MoveItem(int by)
        {
            var list = EditProfile.Entries;
            int i = list.FindIndex(x => x.Id == _ovSel), j = i + by;
            if (i < 0 || j < 0 || j >= list.Count) return;
            (list[i], list[j]) = (list[j], list[i]);
            BuildItemList();
            SelectItem(_ovSel);
            _ovRows[_ovSel].BringIntoView();
            OverlayEdited();
        }

        void Radios(WrapPanel panel, string group, (string value, string key)[] options, string current, Action<string> picked)
        {
            panel.Children.Clear();
            foreach (var (value, key) in options)
            {
                var rb = new RadioButton { Style = (Style)FindResource("Nav"), GroupName = group, IsChecked = value == current, BorderBrush = Brushes.Transparent };
                rb.SetResourceReference(ContentProperty, "L." + key);
                string v = value;
                rb.Checked += (s, e) => { if (!_ovLoading) picked(v); };
                panel.Children.Add(rb);
            }
        }

        void OvLook_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ovBuilt || _ovLoading) return;   // also raised while the page loads
            OvScaleTxt.Text = Math.Round(OvScaleSl.Value) + " %";
            OvOpacityTxt.Text = Math.Round(OvOpacitySl.Value) + " %";
            EditProfile.Scale = Math.Round(OvScaleSl.Value) / 100;
            EditProfile.Opacity = Math.Round(OvOpacitySl.Value) / 100;
            OverlayEdited(true);
        }

        System.Windows.Threading.DispatcherTimer _ovSave;

        /// <summary>Profile changed: preview and real overlay now, file saved a moment later (typing, sliders).</summary>
        void OverlayEdited(bool delayed = false)
        {
            BuildPreview();
            GameOverlay.Refresh();
            _ovSave ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(600), System.Windows.Threading.DispatcherPriority.Background,
                (s, a) => { _ovSave.Stop(); SaveOverlay(); }, Dispatcher);
            _ovSave.Stop();
            if (delayed) _ovSave.Start(); else SaveOverlay();
        }

        void SaveOverlay()
        {
            Settings.Save();
            Games.Save();
        }

        void OvEnabled_Click(object sender, RoutedEventArgs e)
        {
            Settings.Current.OverlayEnabled = OvEnabledChk.IsChecked == true;
            Settings.Save();
            GameOverlay.Refresh();
            App.Engine.Wake();
        }

        void OvBack_Click(object sender, RoutedEventArgs e)
        {
            _ovTarget = null;
            BuildEditor();
        }

        void BuildPreview()
        {
            var p = EditProfile;
            _preview ??= new OverlayView();
            _preview.Build(p);
            _preview.HorizontalAlignment = p.Corner.EndsWith("r") ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _preview.VerticalAlignment = p.Corner.StartsWith("b") ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            if (!OvPreviewHost.Children.Contains(_preview)) { OvPreviewHost.Children.Clear(); OvPreviewHost.Children.Add(_preview); }
            UpdatePreview();
        }

        DateTime _previewSince = DateTime.Now.AddMinutes(-42);

        /// <summary>Real hardware values; the frame values are made up (there is no game in the preview).</summary>
        void UpdatePreview()
        {
            if (_preview == null) return;
            var frames = new double[140];
            for (int i = 0; i < frames.Length; i++) frames[i] = 6.9 + (Rnd.NextDouble() - 0.5) * 1.2 + (i % 37 == 0 ? 6 : 0);
            _preview.Update(new OverlayContext
            {
                Vm = _vm, Since = _previewSince, FpsAvg = 141,
                Fps = new Monitoring.FrameStats { Fps = 144, FrameMs = 6.9, Low1 = 118, Low01 = 96, CpuMs = 3.4, WaitMs = 1.2, Frames = frames }
            });
        }

        void OnOverlayState()
        {
            if (!GamesPage.IsVisible) return;
            OvEnabledChk.IsChecked = Settings.Current.OverlayEnabled;
            RefreshOverlayState();
            RebuildGames();
        }

        void RefreshOverlayState()
        {
            if (!Elevation.IsAdmin) { OvNote.Text = Loc.T("G.NeedAdmin"); OvNote.Foreground = Theme.Brush("Warn"); }
            else if (GameOverlay.FpsError != 0) { OvNote.Text = Loc.F("G.FpsError", GameOverlay.FpsError); OvNote.Foreground = Theme.Brush("Warn"); }
            else { OvNote.Text = Loc.T("G.FpsInfo"); OvNote.Foreground = Theme.Brush("Dim"); }
            var g = GameOverlay.Current;
            string hk = string.IsNullOrEmpty(Settings.Current.HotkeyOverlay) ? "" : "  " + Loc.F("G.Hotkey", Settings.Current.HotkeyOverlay);
            OvNow.Text = (g != null ? Loc.F("G.Now", g.Name) : Loc.T("G.NoGame")) + hk;
        }

        // ================= games list =================
        void OnGamesChanged()
        {
            if (GamesPage.IsVisible) RebuildGames();
        }

        void Scan_Click(object sender, RoutedEventArgs e)
        {
            _scanned = true;
            ScanBtn.IsEnabled = false;
            ScanBtn.SetResourceReference(ContentProperty, "L.G.Scanning");
            Task.Run(Games.ScanInstalled).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (t.Status == TaskStatus.RanToCompletion) Games.Merge(t.Result);
                ScanBtn.IsEnabled = true;
                ScanBtn.SetResourceReference(ContentProperty, "L.G.Scan");
                RebuildGames();
            })));
        }

        void RebuildGames()
        {
            GamesList.Children.Clear();
            var list = Games.Visible.ToList();
            GamesEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            bool first = true;
            foreach (var g in list)
            {
                if (!first) GamesList.Children.Add(new Border { Height = 1, Background = Theme.Brush("Track"), Margin = new Thickness(0, 2, 0, 2) });
                first = false;
                GamesList.Children.Add(GameRow(g));
            }
        }

        FrameworkElement GameRow(GameEntry g)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            foreach (var w in new[] { new GridLength(44), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });

            FrameworkElement icon;
            var img = IconOf(g.Path);
            if (img != null) icon = new Image { Source = img, Width = 30, Height = 30, HorizontalAlignment = HorizontalAlignment.Left };
            else icon = new TextBlock { Text = "", Style = (Style)FindResource("Glyph"), FontSize = 22, Foreground = Theme.Brush("Dim"), HorizontalAlignment = HorizontalAlignment.Left };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            grid.Children.Add(icon);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            text.Children.Add(new TextBlock { Text = g.Name, Style = (Style)FindResource("Strong"), FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            var parts = new List<string>();
            bool running = GameOverlay.Current == g;
            if (running) parts.Add(Loc.T("G.Running"));
            if (!string.IsNullOrEmpty(g.Source)) parts.Add(g.Source);
            if (g.LastPlayed.HasValue && !running) parts.Add(Loc.F("G.Played", Ago(g.LastPlayed.Value)));
            if (g.Minutes >= 1) parts.Add(Loc.F("G.PlayTime", PlayTime(g.Minutes)));
            if (!g.LastPlayed.HasValue) parts.Add(Loc.T("G.NeverPlayed"));
            if (g.Profile != null) parts.Add(Loc.T("G.OwnProfile"));
            text.Children.Add(new TextBlock
            {
                Text = string.Join("  ·  ", parts), Style = (Style)FindResource("Dim"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0),
                Foreground = running ? Theme.Brush("Accent") : Theme.Brush("Dim"), TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = g.Overlay, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            sw.SetResourceReference(ContentProperty, "L.G.OvShort");
            sw.Click += (s, e) => { g.Overlay = sw.IsChecked == true; Games.Save(); GameOverlay.Refresh(); };
            Grid.SetColumn(sw, 2);
            grid.Children.Add(sw);

            var edit = new Button { Style = (Style)FindResource("Secondary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            edit.SetResourceReference(ContentProperty, g.Profile == null ? "L.G.Customize" : "L.G.EditOwn");
            edit.Click += (s, e) =>
            {
                if (g.Profile == null) { g.Profile = Settings.Current.Overlay.Clone(); Games.Save(); }
                _ovTarget = g;
                BuildEditor();
                RebuildGames();
                GamesPage.ScrollToTop();
                GameOverlay.Refresh();
            };
            Grid.SetColumn(edit, 3);
            grid.Children.Add(edit);

            if (g.Profile != null)
            {
                var reset = new Button { Style = (Style)FindResource("IconButton"), Content = "", VerticalAlignment = VerticalAlignment.Center };
                reset.SetResourceReference(ToolTipProperty, "L.G.ResetOwn");
                reset.Click += (s, e) =>
                {
                    g.Profile = null;
                    Games.Save();
                    if (_ovTarget == g) _ovTarget = null;
                    BuildEditor();
                    RebuildGames();
                    GameOverlay.Refresh();
                };
                Grid.SetColumn(reset, 4);
                grid.Children.Add(reset);
            }

            var remove = new Button { Style = (Style)FindResource("IconButton"), Content = "", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            remove.SetResourceReference(ToolTipProperty, "L.G.Remove");
            remove.Click += (s, e) =>
            {
                g.Hidden = true;
                Games.Save();
                if (_ovTarget == g) { _ovTarget = null; BuildEditor(); }
                RebuildGames();
                GameOverlay.Refresh();
            };
            Grid.SetColumn(remove, 5);
            grid.Children.Add(remove);
            return grid;
        }

        static ImageSource IconOf(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (Icons.TryGetValue(path, out var cached)) return cached;
            ImageSource src = null;
            try
            {
                using var ic = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (ic != null)
                {
                    src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                }
            }
            catch { }
            Icons[path] = src;
            return src;
        }

        static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return Loc.T("G.JustNow");
            if (d.TotalHours < 1) return Loc.F("G.MinAgo", (int)d.TotalMinutes);
            if (d.TotalDays < 1) return Loc.F("G.HAgo", (int)d.TotalHours);
            return Loc.F("G.DAgo", (int)d.TotalDays);
        }

        static string PlayTime(double min) => min < 60 ? Math.Round(min) + " min" : (int)(min / 60) + " h " + ((int)(min % 60)).ToString("00");
    }
}
