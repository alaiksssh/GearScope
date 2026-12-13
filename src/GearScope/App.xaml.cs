using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using GearScope.Monitoring;
using WinForms = System.Windows.Forms;

namespace GearScope
{
    public partial class App : Application
    {
        public static Engine Engine { get; private set; }
        public static MainVM VM { get; private set; }
        /// <summary>The phone page, through HubStation (Core\Remote.cs).</summary>
        public static Remote Phone { get; private set; }
        public static App Instance => (App)Current;

        Mutex _mutex;
        EventWaitHandle _showEvent;
        WinForms.NotifyIcon _tray;
        MainWindow _main;
        CompactWindow _compact;
        int _tick;
        bool _exiting, _sessionEnding;
        /// <summary>GearScope quits (tray, Windows shutting down or logging off). WPF then closes every
        /// window: the widgets must not take that for the user closing them, or they would stay closed
        /// at the next start.</summary>
        public bool Ending => _exiting || _sessionEnding;
        // Started by HubStation for a phone (--hub-serve), and not yet opened on the PC.
        bool _hubServe;
        static readonly TimeSpan HubIdle = TimeSpan.FromSeconds(
            int.TryParse(Environment.GetEnvironmentVariable("GEARSCOPE_HUB_IDLE"), out var idleSeconds) && idleSeconds > 0 ? idleSeconds : 300);

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var args = e.Args.Select(a => a.ToLowerInvariant()).ToList();

            // --- installer / maintenance commands (no UI) ---
            if (args.Contains("--register-task")) { Shutdown(Elevation.Register(args.Contains("--autostart")) ? 0 : 1); return; }
            if (args.Contains("--unregister-task")) { Elevation.Unregister(); Shutdown(0); return; }
            if (args.Contains("--uninstall")) { Uninstaller.Cleanup(); Shutdown(0); return; }
            int dump = args.IndexOf("--dump-sensors");
            if (dump >= 0)
            {
                using var hw = new HardwareReader();
                hw.Open();
                Thread.Sleep(1500);
                string file = dump + 1 < e.Args.Length ? e.Args[dump + 1] : Path.Combine(Paths.DataDir, "sensors.txt");
                File.WriteAllText(file, "admin=" + Elevation.IsAdmin + Environment.NewLine + hw.Dump());
                Shutdown(0);
                return;
            }

            int selftest = args.IndexOf("--selftest");
            if (selftest >= 0)
            {
                // logic checks without UI (ping, shortcuts, battery history); writes nothing
                Settings.Load();
                Settings.ReadOnly = true;
                var sb = new System.Text.StringBuilder();
                Hotkeys.TryParse("Ctrl+Alt+M", out var m, out var k);
                sb.AppendLine("parse Ctrl+Alt+M -> " + Hotkeys.Format(m, k));
                Hotkeys.TryParse("Ctrl+Shift+5", out m, out k);
                sb.AppendLine("parse Ctrl+Shift+5 -> " + Hotkeys.Format(m, k));
                sb.AppendLine("parse 'M' (no modifier) valid=" + Hotkeys.TryParse("M", out _, out _));
                sb.AppendLine("register Ctrl+Alt+Shift+F11 -> " + Hotkeys.Set(Hotkeys.Widgets, "Ctrl+Alt+Shift+F11", () => { }));
                Hotkeys.Set(Hotkeys.Widgets, "", () => { });
                var ping = new Monitoring.PingReader { Active = true };
                ping.Start();
                Thread.Sleep(4500);
                var st = ping.Snapshot();
                sb.AppendLine($"ping host={st.Host} last={st.Last} avg={st.Avg:0.0} jitter={st.Jitter:0.0} loss={st.Loss:0}");
                ping.Dispose();
                var bh = Monitoring.BatteryHistory.Instance;
                var dev = new Monitoring.DeviceState { Name = "Selftest Mouse", Pct = 80 };
                bh.Record(new[] { dev });
                dev.Pct = 79; bh.Record(new[] { dev });   // < 60 s after: skipped
                sb.AppendLine("history samples=" + bh.Get("Selftest Mouse", TimeSpan.FromHours(24)).Length + " (expected 1)");
                // measured speed from the real 7-day history (battery life = 100 / rate)
                try
                {
                    var names = File.ReadLines(Path.Combine(Paths.DataDir, "battery_history.tsv")).Select(l => l.Split('\t')[0]).Distinct();
                    foreach (var n in names)
                    {
                        double dis = bh.Rate(n, false), chg = bh.Rate(n, true);
                        sb.AppendLine($"rate {n}: drain={dis:0.00}%/h life={(dis > 0 ? 100 / dis : 0):0}h charge={chg:0.0}%/h");
                    }
                }
                catch (Exception ex) { sb.AppendLine("rate: " + ex.Message); }
                // Windows media session (WinRT) and settings JSON round trip
                try
                {
                    // off the UI thread, like the engine (awaiting on the UI thread would deadlock)
                    var md = System.Threading.Tasks.Task.Run(() => new Monitoring.MediaReader().ReadAsync()).GetAwaiter().GetResult();
                    sb.AppendLine(md == null ? "media: null" : $"media: session={md.HasSession} title={md.Title} source={md.Source}");
                }
                catch (Exception ex) { sb.AppendLine("media: " + ex.GetType().Name + " " + ex.Message); }
                try
                {
                    string json = System.Text.Json.JsonSerializer.Serialize(Settings.Current);
                    var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json);
                    sb.AppendLine($"settings json: {json.Length} chars, round trip ok={System.Text.Json.JsonSerializer.Serialize(back) == json}");
                }
                catch (Exception ex) { sb.AppendLine("settings json: " + ex.GetType().Name + " " + ex.Message); }
                // RAM tooltip: modules name and memory used by Windows (WMI)
                sb.AppendLine("ram name: " + Monitoring.RamInfo.ModulesName());
                sb.AppendLine("ram windows: " + Monitoring.RamInfo.WindowsUsage());
                if (Monitoring.RamInfo.LastError != null) sb.AppendLine("ram error: " + Monitoring.RamInfo.LastError);
                // updates: an answer of the GitHub API as it comes (no network here)
                const string releases = @"[
                  {""tag_name"":""v9.9.9"",""draft"":false,""prerelease"":false,""published_at"":""2026-12-06T10:13:54Z"",""body"":""### Nouveautés\r\n- Premier point.\r\n\r\n### What's new\r\n- First point."",
                   ""assets"":[{""name"":""GearScope-Setup-9.9.9.exe"",""browser_download_url"":""https://example/9.9.9.exe"",""size"":7},
                               {""name"":""GearScope-Setup-9.9.9.exe.sha256"",""browser_download_url"":""https://example/9.9.9.sha256"",""size"":64}]},
                  {""tag_name"":""v9.9.8"",""draft"":false,""prerelease"":false,""body"":"""",
                   ""assets"":[{""name"":""GearScope-Setup-9.9.8.exe"",""browser_download_url"":""https://example/9.9.8.exe"",""size"":7}]},
                  {""tag_name"":""v9.9.10"",""draft"":true,""prerelease"":false,""body"":"""",""assets"":[]},
                  {""tag_name"":""v0.0.1"",""draft"":false,""prerelease"":false,""body"":"""",
                   ""assets"":[{""name"":""GearScope-Setup-0.0.1.exe"",""browser_download_url"":""u"",""size"":7},{""name"":""GearScope-Setup-0.0.1.exe.sha256"",""browser_download_url"":""u"",""size"":64}]}]";
                try
                {
                    var newer = Updater.Pick(Updater.ParseReleases(releases), Updater.Current);
                    sb.AppendLine($"update current={Updater.Current} newer={string.Join(",", newer.Select(r => r.Version))} (expected 9.9.9: 9.9.8 has no sha256, 9.9.10 is a draft)");
                    sb.AppendLine("update news fr=" + string.Join("|", Updater.NewsOf(newer[0].Notes, "fr")) + " en=" + string.Join("|", Updater.NewsOf(newer[0].Notes, "en")));
                    sb.AppendLine("update date fr=" + Updater.LongDate(newer[0].Published, "fr") + " en=" + Updater.LongDate(newer[0].Published, "en") + " (expected 6 décembre 2026, December 6, 2026)");
                    foreach (var (theme, accent) in new[] { ("Default", (string)null), ("Mono", null), ("ocean", "white"), ("nope", "nope") })
                    {
                        var (b, a) = Theme.Resolve(theme, accent);
                        sb.Append($"theme {theme}/{accent}={b}/{a} ");
                    }
                    sb.AppendLine("(expected grey/cyan mono/white ocean/white grey/cyan)");
                    // a headset that never says it charges: levels read every minute, as the Arctis Nova 5 gave them
                    var guess = new Monitoring.ChargeGuess();
                    var t0 = new DateTime(2026, 12, 6, 11, 0, 0, DateTimeKind.Utc);
                    var seen = new System.Collections.Generic.List<string>();
                    int minute = 0;
                    foreach (int level in new[] { 64, 63, 63, 64, 65, 66, 68, 68, 68, 67 })
                        seen.Add(level + (guess.Update(level, false, t0.AddMinutes(minute++)) ? "c" : ""));
                    seen.Add("stall:" + (guess.Update(70, false, t0.AddMinutes(20)) && !guess.Update(70, false, t0.AddMinutes(40)) ? "ok" : "no"));
                    sb.AppendLine("charge guess " + string.Join(" ", seen) + " (expected 64 63 63 64 65c 66c 68c 68c 68c 67 stall:ok)");
                    sb.AppendLine("update sha=" + Updater.ShaOf("0123ABCD *GearScope-Setup-9.9.9.exe\r\n") + " (expected 0123abcd)");
                    sb.AppendLine("update enabled here=" + Updater.Enabled() + " (expected False outside Program Files)");
                    // the news must list the version built, newest first: a release without them shows nothing new
                    bool sorted = News.All.Zip(News.All.Skip(1), (newer, older) => newer.Version > older.Version).All(ok => ok);
                    sb.AppendLine("news current=" + Updater.Current + " listed=" + (News.Of(Updater.Current) != null) + " sorted=" + sorted + " (expected listed=True sorted=True)");
                }
                catch (Exception ex) { sb.AppendLine("update: " + ex.GetType().Name + " " + ex.Message); }
                try
                {
                    // The phone page: refused without the key of the run, its files served with it, the link
                    // written and taken back. In a folder of the test: never HubStation's own links.
                    string links = Path.Combine(Path.GetTempPath(), "gearscope-selftest-links-" + Environment.ProcessId);
                    Environment.SetEnvironmentVariable("HUBSTATION_LINKS", links);
                    using (var remote = new Remote(null, null, Dispatcher))
                    {
                        remote.Start();
                        string Ask(string path, string key)
                        {
                            using var client = new System.Net.Sockets.TcpClient("127.0.0.1", remote.Port);
                            var stream = client.GetStream();
                            const string End = "\r\n";
                            var head = "GET " + path + " HTTP/1.1" + End + "Host: 127.0.0.1" + End + (key == null ? "" : "x-hub-key: " + key + End) + End;
                            stream.Write(System.Text.Encoding.ASCII.GetBytes(head));
                            using var reader = new StreamReader(stream);
                            return reader.ReadToEnd().Split(' ')[1];
                        }
                        string link = Path.Combine(links, "gearscope.json");
                        sb.AppendLine("phone page: no key=" + Ask("/", null) + " wrong key=" + Ask("/app.js", "x" + remote.Key.Substring(1))
                            + " page=" + Ask("/", remote.Key) + " script=" + Ask("/app.js", remote.Key) + " other=" + Ask("/../settings.json", remote.Key)
                            + " link=" + File.Exists(link) + " (expected 403 403 200 200 404 True)");
                        remote.Dispose();
                        sb.AppendLine("phone link removed at exit=" + !File.Exists(link) + " (expected True)");
                    }
                    try { Directory.Delete(links, true); } catch { }
                }
                catch (Exception ex) { sb.AppendLine("phone page: " + ex.GetType().Name + " " + ex.Message); }
                try
                {
                    // Widgets at the next start. Never shown here: settings in memory only (read-only).
                    var s = Settings.Current;
                    // Its screen not there yet: the saved place is kept until the user moves the widget.
                    s.CompactX = -50000; s.CompactY = 300;
                    var bar = new CompactWindow(null);
                    bool waits = Widgets.Waiting(bar);
                    bar.Left = 10; bar.SavePosition();
                    bool kept = s.CompactX == -50000;
                    Widgets.Settle(bar); bar.SavePosition();
                    sb.AppendLine($"widget off screen: waits={waits} kept={kept} moved={s.CompactX == 10} (expected True True True)");
                    // Closed by the user: closed at the next start. Closed because GearScope or Windows ends: open.
                    s.CompactOpen = true;
                    bar.Close();
                    bool byUser = s.CompactOpen;
                    s.CompactOpen = true;
                    _sessionEnding = true;
                    new CompactWindow(null).Close();
                    _sessionEnding = false;
                    sb.AppendLine($"widget open at next start: closed by user={byUser} at session end={s.CompactOpen} (expected False True)");
                }
                catch (Exception ex) { sb.AppendLine("widgets: " + ex.GetType().Name + " " + ex.Message); }
                File.WriteAllText(selftest + 1 < e.Args.Length ? e.Args[selftest + 1] : Path.Combine(Paths.DataDir, "selftest.txt"), sb.ToString());
                Shutdown(0);
                return;
            }

            int memtest = args.IndexOf("--memtest");
            // --phone-serve <seconds>: the phone page alone, with no window, for HubStation's checks.
            // Like --snapshot it runs beside the user's GearScope, and never shows or touches it.
            int phoneServe = args.IndexOf("--phone-serve");
            bool snapshot = args.Contains("--snapshot") || memtest >= 0 || phoneServe >= 0;
            // --hub-serve: started by HubStation because a phone opened GearScope's page while GearScope was
            // closed. No window and no widgets, and it quits once no phone asked anything for HubIdle.
            // The admin task takes no arguments: a marker file of a few seconds carries the wish across.
            string hubMarker = Path.Combine(Paths.DataDir, "hub-serve.start");
            _hubServe = args.Contains("--hub-serve");

            // --- not elevated: restart through the scheduled task (admin, no UAC prompt) ---
            if (!snapshot && !Elevation.IsAdmin && !args.Contains("--no-elevate") && Elevation.TaskExists(Elevation.TaskName))
            {
                if (_hubServe) try { File.WriteAllText(hubMarker, DateTime.UtcNow.ToString("o")); } catch { }
                if (Elevation.RunTask())
                {
                    Shutdown(0);
                    return;
                }
            }
            if (!_hubServe && args.Contains("--from-task"))
            {
                try
                {
                    if (File.Exists(hubMarker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(hubMarker) < TimeSpan.FromSeconds(30)) _hubServe = true;
                    File.Delete(hubMarker);
                }
                catch { }
            }

            // --- single instance: a second launch shows the running one ---
            // GEARSCOPE_CHECK: a check of --hub-serve runs beside the user's GearScope, under names of its
            // own and with read-only settings: it never shows nor changes the user's.
            bool check = Environment.GetEnvironmentVariable("GEARSCOPE_CHECK") == "1";
            string instance = check ? @"Local\GearScope.Check" : @"Local\GearScope";
            bool created;
            try { _mutex = new Mutex(true, snapshot ? @"Local\GearScope.Snapshot" : instance + ".Instance", out created); }
            catch (UnauthorizedAccessException) { created = false; }
            if (!created)
            {
                try { EventWaitHandle.OpenExisting(instance + ".Show").Set(); } catch { }
                Shutdown(0);
                return;
            }
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, snapshot ? @"Local\GearScope.SnapshotShow" : instance + ".Show");
            new Thread(() =>
            {
                while (true)
                {
                    _showEvent.WaitOne();
                    Dispatcher.BeginInvoke(new Action(ShowMain));
                }
            }) { IsBackground = true }.Start();

            DispatcherUnhandledException += (s, ex) => { Log.Write("[ui] " + ex.Exception); ex.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, ex) => Log.Write("fatal: " + ex.ExceptionObject);

            Settings.Load();
            Games.Load();
            // software rendering by default: no Direct3D device, far less memory for small windows
            bool software = memtest >= 0 ? !args.Contains("hw") : !Settings.Current.GpuRender;
            if (software) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            Theme.Apply(Settings.Current.Theme, Settings.Current.Accent);
            Loc.Apply(Settings.Current.Language);
            if (snapshot || check) Settings.ReadOnly = true;
            News.Init();
            Log.Write("Start " + Updater.Current + ", admin=" + Elevation.IsAdmin + ", args=" + string.Join(" ", e.Args));

            VM = new MainVM();
            Engine = new Engine(VM, Dispatcher);
            CreateTray();
            Engine.Ticked += OnTick;
            Engine.FullScreenChanged += g => Dispatcher.BeginInvoke(new Action(() => OnFullScreen(g)));
            Engine.GameChanged += (pid, hwnd) => Dispatcher.BeginInvoke(new Action(() => GameOverlay.OnGame(pid, hwnd)));

            Theme.Changed += () => VM.Media.UpdateAccent();
            Theme.WatchWindows();
            Loc.Changed += BuildTrayMenu;

            if (memtest >= 0) { RunMemTest(e.Args, memtest, software, !args.Contains("none")); return; }

            if (phoneServe >= 0)
            {
                int seconds = phoneServe + 1 < e.Args.Length && int.TryParse(e.Args[phoneServe + 1], out var given) ? given : 60;
                Engine.Mode = Engine.ViewMode.Tray;
                Engine.Start();
                Phone = new Remote(VM, Engine, Dispatcher);
                Phone.Start();
                var stop = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 5, 3600)) };
                stop.Tick += (s, a) => { stop.Stop(); ExitApp(); };
                stop.Start();
                return;
            }

            int snap = args.IndexOf("--snapshot");
            if (snap >= 0)
            {
                // test mode: draws the windows off screen into PNG files, never takes the focus
                Settings.ReadOnly = true;
                _main = new MainWindow(VM);
                string dir = snap + 1 < e.Args.Length ? e.Args[snap + 1] : Paths.DataDir;
                Engine.Start();
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
                t.Tick += (s, a) => { t.Stop(); TakeSnapshots(dir); ExitApp(); };
                t.Start();
                return;
            }

            if (_hubServe)
            {
                // For the phone alone: the engine reads in the tray's way until the page asks.
                Log.Write("started by HubStation for a phone: no window");
                Engine.Start();
                UpdateMode();
                Phone = new Remote(VM, Engine, Dispatcher) { Background = () => _hubServe };
                Phone.Start();
                var idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(HubIdle.TotalSeconds / 4, 1, 30)) };
                idle.Tick += (s, a) =>
                {
                    if (!_hubServe) { idle.Stop(); return; }
                    if (Phone.IdleFor < HubIdle) return;
                    Log.Write("no phone for " + (int)HubIdle.TotalSeconds + " s: the background GearScope quits");
                    idle.Stop();
                    ExitApp();
                };
                idle.Start();
                return;
            }

            bool hidden = args.Contains("--autostart") && Settings.Current.StartInTray;
            if (!hidden) ShowMain();
            StartUsual();
        }

        /// <summary>Widgets, hotkeys, phone page and updates: what a start on the PC runs.</summary>
        void StartUsual()
        {
            if (Settings.Current.CompactOpen) ShowCompact();
            if (Settings.Current.PlayerOpen) ShowPlayer();
            Engine.Start();
            UpdateMode();
            ApplyHotkeys();
            Phone ??= new Remote(VM, Engine, Dispatcher);
            Phone.Start();
            Updater.Changed += OnUpdateChanged;
            if (Updater.Enabled()) Updater.Start(Dispatcher);
        }

        /// <summary>A GearScope started for a phone becomes the usual one: the user started it on the PC.</summary>
        void LeaveHubServe()
        {
            if (!_hubServe) return;
            _hubServe = false;
            Log.Write("started on the PC: the background GearScope becomes the usual one");
            if (Settings.Current.CompactOpen) ShowCompact();
            if (Settings.Current.PlayerOpen) ShowPlayer();
            ApplyHotkeys();
            Phone?.Relink();
            Updater.Changed += OnUpdateChanged;
            if (Updater.Enabled()) Updater.Start(Dispatcher);
        }

        // ---------------- updates ----------------
        Version _announced;
        /// <summary>A version announced whose window has not shown yet: it waits for the dashboard.</summary>
        Version _windowFor;
        bool _announceAfterGame;
        Updater.Stage _trayStage;
        WinForms.ToolStripItem _downloadItem;

        /// <summary>A newer version is told once, never over a full-screen game (it waits for the game to
        /// end): in its window when the dashboard is open, otherwise by a notification, and the window
        /// opens with the dashboard. The tray menu and the status bar follow every change.</summary>
        void OnUpdateChanged()
        {
            // The menu is rebuilt when the stage changes; during the download only its percent moves,
            // so that an open menu stays open.
            if (Updater.State == Updater.Stage.Downloading && _trayStage == Updater.Stage.Downloading && _downloadItem != null)
                _downloadItem.Text = Loc.F("Up.Downloading", Updater.Found.Version, Math.Round(Updater.Share * 100));
            else BuildTrayMenu();
            _main?.ShowUpdate();
            var found = Updater.Found;
            if (found == null || found.Version == _announced || Updater.State != Updater.Stage.Offered) return;
            if (Engine.FullScreen) { _announceAfterGame = true; return; }
            _announced = found.Version;
            _announceAfterGame = false;
            _windowFor = found.Version;
            if (_main != null && _main.IsVisible && _main.WindowState != WindowState.Minimized) _main.ShowPending();
            else _tray?.ShowBalloonTip(10000, Loc.F("Up.Available", found.Version), Loc.T("Up.Balloon"), WinForms.ToolTipIcon.Info);
        }

        /// <summary>Whether the window of a version just announced is still to be shown; it shows once.</summary>
        public bool TakeAnnounce()
        {
            var found = Updater.Found;
            bool show = _windowFor != null && found != null && found.Version == _windowFor
                && (Updater.State == Updater.Stage.Offered || Updater.State == Updater.Stage.Failed);
            if (show) _windowFor = null;
            return show;
        }

        /// <summary>"Installer et redémarrer": during the download it waits for the end, then the
        /// installer replaces the app and opens it again.</summary>
        public void InstallUpdate()
        {
            if (Updater.Wait()) return;
            if (Updater.Install(true)) ExitApp();
            else if (!Updater.Installing) _tray?.ShowBalloonTip(8000, "GearScope", Loc.T("Up.Refused"), WinForms.ToolTipIcon.Warning);
        }

        // ---------------- global shortcuts ----------------
        bool _barHiddenByKey, _playerHiddenByKey;
        /// <summary>Shortcuts that could not be registered (taken by another app).</summary>
        public System.Collections.Generic.List<int> HotkeyFailed { get; private set; } = new System.Collections.Generic.List<int>();

        /// <summary>Registers both shortcuts from the settings; returns the ones that failed.</summary>
        public System.Collections.Generic.List<int> ApplyHotkeys()
        {
            var failed = new System.Collections.Generic.List<int>();
            if (!Hotkeys.Set(Hotkeys.Widgets, Settings.Current.HotkeyWidgets, ToggleWidgets)) failed.Add(Hotkeys.Widgets);
            if (!Hotkeys.Set(Hotkeys.App, Settings.Current.HotkeyApp, ToggleMainByKey)) failed.Add(Hotkeys.App);
            if (!Hotkeys.Set(Hotkeys.Overlay, Settings.Current.HotkeyOverlay, GameOverlay.Toggle)) failed.Add(Hotkeys.Overlay);
            foreach (var f in failed) Log.Write("hotkey " + f + " not registered (used by another app?)");
            HotkeyFailed = failed;
            return failed;
        }

        /// <summary>Shortcut: hides the widgets on screen, or shows again the ones it hid (both if none).</summary>
        public void ToggleWidgets()
        {
            if (CompactVisible || PlayerVisible)
            {
                _barHiddenByKey = CompactVisible;
                _playerHiddenByKey = PlayerVisible;
                if (_barHiddenByKey) CloseCompact();
                if (_playerHiddenByKey) ClosePlayer();
                return;
            }
            if (!_barHiddenByKey && !_playerHiddenByKey) _barHiddenByKey = _playerHiddenByKey = true;
            if (_barHiddenByKey) ShowCompact();
            if (_playerHiddenByKey) ShowPlayer();
        }

        void ToggleMainByKey()
        {
            if (_main != null && _main.IsVisible && _main.IsActive && _main.WindowState != WindowState.Minimized) HideMain();
            else ShowMain();
        }

        // ---------------- game mode ----------------
        bool _barHiddenByGame, _playerHiddenByGame;

        /// <summary>A full-screen app starts. Game mode: give the memory back (the engine reads
        /// every 5 s by itself). "Hide in full screen": hide the widgets not kept on top; shown again after.</summary>
        void OnFullScreen(bool on)
        {
            if (on)
            {
                bool hide = Settings.Current.HideFullscreen;
                _barHiddenByGame = hide && CompactVisible && !Settings.Current.CompactTopmost;
                _playerHiddenByGame = hide && PlayerVisible && !Settings.Current.PlayerTopmost;
                if (_barHiddenByGame) _compact.Hide();
                if (_playerHiddenByGame) _player.Hide();
                UpdateMode();
                if (Settings.Current.GameMode) Dispatcher.BeginInvoke(new Action(SelfUsage.Trim), DispatcherPriority.ApplicationIdle);
            }
            else
            {
                if (_barHiddenByGame && Settings.Current.CompactOpen && _compact != null) _compact.Show();
                if (_playerHiddenByGame && Settings.Current.PlayerOpen && _player != null) _player.Show();
                _barHiddenByGame = _playerHiddenByGame = false;
                UpdateMode();
                if (_announceAfterGame) OnUpdateChanged();
            }
        }

        // ---------------- "fully charged" notification ----------------
        readonly System.Collections.Generic.Dictionary<string, (bool chg, int pct)> _lastBat = new System.Collections.Generic.Dictionary<string, (bool, int)>();
        readonly System.Collections.Generic.HashSet<string> _fullSaid = new System.Collections.Generic.HashSet<string>();

        /// <summary>Once per charge: the device was charging below 100 % and is now at 100 %.</summary>
        void CheckFullCharge()
        {
            foreach (var d in VM.Devices)
            {
                if (!d.Online || d.Key == null) continue;
                int pct = (int)Math.Round(d.Pct);
                if (_lastBat.TryGetValue(d.Key, out var prev) && prev.chg && prev.pct < 100 && pct >= 100
                    && Settings.Current.NotifyFull && _fullSaid.Add(d.Key))
                    _tray?.ShowBalloonTip(8000, Loc.F("Ntf.FullTitle", d.Name), Loc.T("Ntf.FullText"), WinForms.ToolTipIcon.Info);
                if (pct < 95) _fullSaid.Remove(d.Key);
                _lastBat[d.Key] = (d.Charging, pct);
            }
        }

        // ---------------- dashboard memory ----------------
        DispatcherTimer _releaseTimer;

        /// <summary>The dashboard has been in the tray for 30 s: destroy it (rebuilt in about
        /// a second on the next open) and give its memory back to Windows.</summary>
        void ScheduleRelease()
        {
            if (Settings.ReadOnly || _main == null || _main.IsVisible) { _releaseTimer?.Stop(); return; }
            _releaseTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (s, a) =>
            {
                _releaseTimer.Stop();
                if (_main == null || _main.IsVisible) return;
                try { _main.SaveWindow(); } catch { }
                var m = _main;
                _main = null;
                m.Release();
                UpdateMode();
                Dispatcher.BeginInvoke(new Action(SelfUsage.Trim), DispatcherPriority.ApplicationIdle);
            }, Dispatcher);
            if (!_releaseTimer.IsEnabled) _releaseTimer.Start();
        }

        /// <summary>Test mode: shows the dashboard and both widgets off screen (never activated,
        /// no taskbar button) for 20 s, then writes the memory and CPU used.</summary>
        void RunMemTest(string[] raw, int at, bool software, bool windows)
        {
            Settings.ReadOnly = true;
            string file = at + 1 < raw.Length ? raw[at + 1] : Path.Combine(Paths.DataDir, "memtest.txt");
            if (windows)
            {
                _main = new MainWindow(VM);
                _compact = new CompactWindow(VM);
                _player = new PlayerWindow(VM);
                int i = 0;
                foreach (Window w in new Window[] { _main, _compact, _player })
                {
                    w.WindowState = WindowState.Normal;
                    w.WindowStartupLocation = WindowStartupLocation.Manual;
                    w.Left = -20000 + 1500 * i++;
                    w.Top = -20000;
                    w.ShowActivated = false;
                    w.ShowInTaskbar = false;
                    w.Topmost = false;
                    w.Show();
                }
            }
            Engine.Start();
            UpdateMode();
            int sec = 0;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            t.Tick += (s, a) =>
            {
                if (++sec == 6) SelfUsage.Cpu();
                if (sec < 26) return;
                t.Stop();
                string r = $"render={(software ? "software" : "hardware")} windows={windows} cpu={SelfUsage.Cpu():0.00}% private={SelfUsage.Memory() / 1048576} MB commit={SelfUsage.Commit() / 1048576} MB gc={GC.GetTotalMemory(false) / 1048576} MB";
                SelfUsage.Trim();
                Thread.Sleep(1500);
                r += $" after-trim={SelfUsage.Memory() / 1048576} MB commit={SelfUsage.Commit() / 1048576} MB";
                File.AppendAllText(file, r + Environment.NewLine);
                ExitApp();
            };
            t.Start();
        }

        void Pump() => Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));

        /// <summary>Draws a window's content into a PNG without showing the window
        /// (works even with the screen locked or the remote session disconnected).</summary>
        void Render(Window w, string file)
        {
            var content = (FrameworkElement)w.Content;
            w.Content = null;
            var host = new System.Windows.Controls.Border { Background = w.Background, Child = content, DataContext = w.DataContext };
            System.Windows.Documents.TextElement.SetFontFamily(host, w.FontFamily);
            System.Windows.Documents.TextElement.SetForeground(host, w.Foreground);
            double width = double.IsNaN(w.Width) ? double.PositiveInfinity : w.Width;
            double height = double.IsNaN(w.Height) ? double.PositiveInfinity : w.Height;
            Size size = default;
            for (int i = 0; i < 4; i++)
            {
                host.Measure(new Size(width, height));
                size = new Size(double.IsInfinity(width) ? host.DesiredSize.Width : width, double.IsInfinity(height) ? host.DesiredSize.Height : height);
                host.Arrange(new Rect(size));
                host.UpdateLayout();
                Pump();
                Thread.Sleep(60);
            }
            try
            {
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(size.Width)), Math.Max(1, (int)Math.Ceiling(size.Height)), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(host);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var fs = File.Create(file);
                enc.Save(fs);
            }
            finally
            {
                host.Child = null;
                w.Content = content;
            }
        }

        void TakeSnapshots(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                Settings.Current.GameMode = false;   // read-only: draw everything even during a game
                Engine.Mode = Engine.ViewMode.Full;
                Engine.PlayerVisible = true;
                Engine.Visible = new System.Collections.Generic.HashSet<string> { "cpu", "gpu", "ram", "devices", "disks", "media", "procs", "sensors", "system" };
                Engine.Wake();
                Thread.Sleep(2500);
                for (int i = 0; i < 10; i++) { Pump(); Thread.Sleep(100); }
                Render(_main, Path.Combine(dir, "dashboard.png"));
                _main.SelectPage(1); Render(_main, Path.Combine(dir, "widgets.png"));
                _main.SelectPage(2); Render(_main, Path.Combine(dir, "settings.png"));
                // the settings in two other themes: the previews follow the choice
                foreach (var (theme, accent) in new[] { ("pastel", "violet"), ("light", "white") })
                {
                    Theme.Apply(theme, accent);
                    _main.RebuildThemes();
                    Render(_main, Path.Combine(dir, $"settings-{theme}.png"));
                }
                Theme.Apply(Settings.Current.Theme, Settings.Current.Accent);
                _main.RebuildThemes();
                _main.SelectPage(3); Render(_main, Path.Combine(dir, "games.png"));
                // the overlay itself, in both layouts, over a game-like background
                foreach (bool hz in new[] { false, true })
                {
                    var ov = new OverlayView();
                    var prof = Settings.Current.Overlay.Clone();
                    prof.Horizontal = hz;
                    foreach (var en in prof.Entries) { en.On = true; if (en.Id == "frametime" || en.Id == "gpu") en.Mode = "both"; }
                    ov.Build(prof);
                    var fr = Enumerable.Range(0, 140).Select(k => 6.9 + (k % 9) * 0.15 + (k % 37 == 0 ? 6 : 0)).ToArray();
                    for (int k = 0; k < 30; k++)
                        ov.Update(new OverlayContext { Vm = VM, FpsAvg = 141, Since = DateTime.Now.AddMinutes(-42), Fps = new Monitoring.FrameStats { Fps = 143.6, FrameMs = 6.96, Low1 = 97.2, Low01 = 80, CpuMs = 3.4, WaitMs = 1.2, Frames = fr } });
                    var bgGame = new System.Windows.Controls.Border { Padding = new Thickness(14), Child = ov, Background = new System.Windows.Media.LinearGradientBrush(System.Windows.Media.Color.FromRgb(70, 110, 160), System.Windows.Media.Color.FromRgb(190, 170, 120), 30) };
                    var ovWin = new Window { WindowStyle = WindowStyle.None, ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight, FontFamily = (System.Windows.Media.FontFamily)FindResource("Ui"), Content = bgGame };
                    Render(ovWin, Path.Combine(dir, hz ? "overlay-line.png" : "overlay.png"));
                    ovWin.Close();
                }
                _compact ??= new CompactWindow(VM); Render(_compact, Path.Combine(dir, "bar.png"));
                _player ??= new PlayerWindow(VM); Render(_player, Path.Combine(dir, "player.png"));
                // tooltips and battery history (normally only on hover / click)
                var tips = new System.Windows.Controls.StackPanel { Margin = new Thickness(10) };
                tips.Children.Add(new Controls.GraphTip { Title = "CPU", Body = VM.Cpu.Tip, Values = VM.Cpu.History, Stroke = Theme.Brush("Cpu") });
                tips.Children.Add(new Controls.GraphTip { Title = "Ping", Body = VM.Net.PingTip, Values = VM.Net.HistPing, Max = 0, Stroke = VM.Net.PingBrush, Margin = new Thickness(0, 14, 0, 0) });
                if (VM.Devices.Count > 0)
                    tips.Children.Add(new Controls.GraphTip { Title = VM.Devices[0].Name, Body = VM.Devices[0].TipBody, Samples = VM.Devices[0].BatHistory, Stroke = VM.Devices[0].Brush, Caption = Loc.T("Tip.Last24"), Margin = new Thickness(0, 14, 0, 0) });
                var tipWin = new Window { WindowStyle = WindowStyle.None, ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight, Background = Theme.Brush("SurfaceAlt"), Foreground = Theme.Brush("Text"), Content = tips };
                Render(tipWin, Path.Combine(dir, "tooltips.png"));
                tipWin.Close();
                // loading skeletons (normally only seen for a second at start)
                var sk = new System.Windows.Controls.WrapPanel { Width = 1260, Margin = new Thickness(10) };
                foreach (var (kind, w) in new[] { ("gauge", 300.0), ("list", 300.0), ("lines", 300.0), ("bars", 610.0), ("media", 610.0), ("cols", 610.0) })
                {
                    var card = new System.Windows.Controls.Border { Width = w, Height = 250, Margin = new Thickness(0, 0, 10, 10), Style = (Style)FindResource("Card") };
                    var g = new System.Windows.Controls.Grid();
                    g.Children.Add(new System.Windows.Controls.TextBlock { Text = kind.ToUpperInvariant(), Style = (Style)FindResource("Label"), HorizontalAlignment = HorizontalAlignment.Left });
                    g.Children.Add(new Controls.Loader { Kind = kind });
                    card.Child = g;
                    sk.Children.Add(card);
                }
                var skWin = new Window { WindowStyle = WindowStyle.None, ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight, Background = Theme.Brush("Bg"), Foreground = Theme.Brush("Text"), Content = sk };
                Render(skWin, Path.Combine(dir, "skeleton.png"));
                skWin.Close();
                if (VM.Devices.Count > 0) { var bw = new BatteryWindow(VM.Devices[0]); Render(bw, Path.Combine(dir, "battery.png")); bw.Close(); }
                // the window of an update at each stage, then the status bar alone, then what's new
                // (normally only when GitHub has a newer version, or after an update)
                var fake = new Updater.Release
                {
                    Version = new Version(9, 9, 9),
                    Notes = "### Nouveautés\n- Premier point.\n- Second point.\n\n### What's new\n- First point.\n- Second point.\n",
                    Published = new DateTime(2026, 12, 6),
                };
                var older = new Updater.Release
                {
                    Version = new Version(9, 9, 8),
                    Notes = "### Nouveautés\n- Point plus ancien.\n\n### What's new\n- Older point.\n",
                    Published = new DateTime(2026, 12, 5),
                };
                _main.SelectPage(0);
                // the app follows the updater through OnUpdateChanged, not hooked in this mode
                Action follow = _main.ShowUpdate;
                Updater.Changed += follow;
                foreach (var (stage, share, waiting, name) in new[] { (Updater.Stage.Offered, 0.0, false, "update-offered"), (Updater.Stage.Downloading, 0.42, false, "update-downloading"),
                    (Updater.Stage.Downloading, 0.42, true, "update-waiting"), (Updater.Stage.Ready, 1.0, false, "update-ready"), (Updater.Stage.Failed, 0.0, false, "update-failed") })
                {
                    Updater.Pretend(stage, fake, share, waiting);
                    _main.OpenUpdate();
                    Render(_main, Path.Combine(dir, name + ".png"));
                }
                Updater.Pretend(Updater.Stage.Offered, fake, newer: new[] { fake, older });
                _main.OpenUpdate();
                Render(_main, Path.Combine(dir, "update-several.png"));
                Loc.Apply("fr");
                Updater.Pretend(Updater.Stage.Ready, fake, 1);
                Render(_main, Path.Combine(dir, "update-ready-fr.png"));
                Updater.Pretend(Updater.Stage.Downloading, fake, 0.42);
                _main.CloseForTests();
                Render(_main, Path.Combine(dir, "status-downloading-fr.png"));
                Updater.Pretend(Updater.Stage.Ready, fake, 1);
                Render(_main, Path.Combine(dir, "status-ready-fr.png"));
                Loc.Apply("en");
                Updater.Pretend(Updater.Stage.Offered, fake);
                Render(_main, Path.Combine(dir, "status-offered.png"));
                Updater.Pretend(Updater.Stage.None, null);
                _main.OpenNews(Updater.Current, false);
                Render(_main, Path.Combine(dir, "news.png"));
                Loc.Apply("fr");
                _main.OpenNews(News.All[^1].Version, false);
                Render(_main, Path.Combine(dir, "news-oldest-fr.png"));
                _main.CloseForTests();
                Updater.Changed -= follow;
                Loc.Apply("fr");
                _main.SelectPage(0); Render(_main, Path.Combine(dir, "dashboard-fr.png"));
                _main.SelectPage(1); Render(_main, Path.Combine(dir, "widgets-fr.png"));
                Render(_player, Path.Combine(dir, "player-fr.png"));
                // memory with the dashboard built, then after releasing it (what the tray mode saves)
                Loc.Apply("en");
                SelfUsage.Cpu();
                Thread.Sleep(3000);
                var mem = new System.Text.StringBuilder();
                mem.AppendLine($"cpu last 3 s = {SelfUsage.Cpu():0.00} %");
                mem.AppendLine($"with dashboard: private WS = {SelfUsage.Memory() / 1048576} MB, GC heap = {GC.GetTotalMemory(false) / 1048576} MB");
                var m = _main; _main = null; m.Release();
                for (int i = 0; i < 5; i++) { Pump(); Thread.Sleep(100); }
                SelfUsage.Trim();
                Thread.Sleep(1500);
                mem.AppendLine($"released + trim: private WS = {SelfUsage.Memory() / 1048576} MB, GC heap = {GC.GetTotalMemory(false) / 1048576} MB");
                File.WriteAllText(Path.Combine(dir, "memory.txt"), mem.ToString());
            }
            catch (Exception ex) { Log.Error("snapshot", ex); }
        }

        void BuildTrayMenu()
        {
            if (_tray == null) return;
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add(Loc.T("Tray.Open"), null, (s, e) => ShowMain());
            menu.Items.Add(Loc.T("W.Bar"), null, (s, e) => ToggleCompact());
            menu.Items.Add(Loc.T("W.Player"), null, (s, e) => TogglePlayer());
            var found = Updater.Found;
            _trayStage = Updater.State;
            _downloadItem = null;
            if (found != null)
            {
                menu.Items.Add(new WinForms.ToolStripSeparator());
                switch (Updater.State)
                {
                    case Updater.Stage.Offered:
                    case Updater.Stage.Failed:
                        menu.Items.Add(Loc.F("Up.TrayDownload", found.Version), null, (s, e) => Updater.Download());
                        break;
                    case Updater.Stage.Downloading:
                        _downloadItem = menu.Items.Add(Loc.F("Up.Downloading", found.Version, Math.Round(Updater.Share * 100)));
                        _downloadItem.Enabled = false;
                        break;
                    case Updater.Stage.Ready:
                        menu.Items.Add(Loc.F("Up.TrayInstall", found.Version), null, (s, e) => InstallUpdate());
                        break;
                }
            }
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(Loc.T("Tray.Exit"), null, (s, e) => ExitApp());
            var old = _tray.ContextMenuStrip;
            _tray.ContextMenuStrip = menu;
            old?.Dispose();
        }

        // ---------------- music player widget ----------------
        PlayerWindow _player;

        public void ShowPlayer()
        {
            _player ??= new PlayerWindow(VM);
            _player.Show();
            Settings.Current.PlayerOpen = true;
            Settings.Save();
            UpdateMode();
        }

        public void ClosePlayer()
        {
            _player?.Hide();
            Settings.Current.PlayerOpen = false;
            Settings.Save();
            UpdateMode();
        }

        public void TogglePlayer()
        {
            if (PlayerVisible) ClosePlayer(); else ShowPlayer();
        }

        public bool PlayerVisible => _player != null && _player.IsVisible;
        public CompactWindow Bar => _compact;

        void CreateTray()
        {
            System.Drawing.Icon icon;
            try
            {
                var s = GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream;
                icon = new System.Drawing.Icon(s, WinForms.SystemInformation.SmallIconSize);
            }
            catch { icon = System.Drawing.SystemIcons.Application; }

            _tray = new WinForms.NotifyIcon { Icon = icon, Text = "GearScope", Visible = true };
            BuildTrayMenu();
            // first start after the installation: say where the app lives
            if (!Settings.Current.TrayTipShown && !Settings.ReadOnly)
            {
                _tray.ShowBalloonTip(12000, Loc.T("Tray.FirstTitle"), Loc.T("Tray.FirstText"), WinForms.ToolTipIcon.Info);
                Settings.Current.TrayTipShown = true;
                Settings.Save();
            }
            _tray.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) ShowMain(); };
            // The notification of an update opens the dashboard, where its window shows.
            _tray.BalloonTipClicked += (s, e) => { if (Updater.Found != null) ShowMain(); };
        }

        void OnTick()
        {
            CheckFullCharge();
            if (_tray == null || ++_tick % 3 != 0) return;
            string t = Engine.TrayText;
            _tray.Text = t.Length > 127 ? t.Substring(0, 127) : t;
        }

        public void ShowMain()
        {
            if (_exiting) return;
            LeaveHubServe();
            _main ??= new MainWindow(VM);
            if (!_main.IsVisible) _main.Show();
            if (_main.WindowState == WindowState.Minimized) _main.WindowState = Settings.Current.WinMax ? WindowState.Maximized : WindowState.Normal;
            _main.Activate();
            _main.Topmost = true;
            _main.Topmost = false;
            UpdateMode();
            _main.ShowPending();
        }

        public void HideMain()
        {
            _main?.Hide();
            UpdateMode();
        }

        public void ShowCompact()
        {
            _compact ??= new CompactWindow(VM);
            _compact.Show();
            Settings.Current.CompactOpen = true;
            Settings.Save();
            UpdateMode();
        }

        public void CloseCompact()
        {
            _compact?.Hide();
            Settings.Current.CompactOpen = false;
            Settings.Save();
            UpdateMode();
        }

        public void ToggleCompact()
        {
            if (_compact != null && _compact.IsVisible) CloseCompact(); else ShowCompact();
        }

        public bool CompactVisible => _compact != null && _compact.IsVisible;

        /// <summary>Tells the engine what is on screen, so it reads only what is needed.</summary>
        public void UpdateMode()
        {
            if (Engine == null) return;
            bool mainOn = _main != null && _main.IsVisible && _main.WindowState != WindowState.Minimized;
            Engine.Mode = mainOn ? Engine.ViewMode.Full : CompactVisible ? Engine.ViewMode.Compact : Engine.ViewMode.Tray;
            Engine.PlayerVisible = PlayerVisible;
            if (_main != null) { Engine.Visible = _main.VisibleBlocks(); _main.RefreshWidgets(); }
            else Engine.Visible = new System.Collections.Generic.HashSet<string>();
            ScheduleRelease();
            Engine.Wake();
        }

        public void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            try { _main?.SaveWindow(); _compact?.SavePosition(); _player?.SavePosition(); Settings.Save(); } catch { }
            // Quit with a version downloaded: it goes in now, and GearScope stays closed.
            if (Updater.State == Updater.Stage.Ready && !Updater.Installing) Updater.Install(false);
            try { GameOverlay.Shutdown(); } catch { }
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            try { Phone?.Dispose(); } catch { }
            try { Engine?.Dispose(); } catch { }
            Shutdown(0);
        }

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            _sessionEnding = true;
            Log.Write("Windows session ends (" + e.ReasonSessionEnding + "): widgets kept open for the next start");
            try { _main?.SaveWindow(); _compact?.SavePosition(); _player?.SavePosition(); Settings.Save(); } catch { }
            base.OnSessionEnding(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { if (_tray != null) _tray.Visible = false; } catch { }
            base.OnExit(e);
        }
    }
}
