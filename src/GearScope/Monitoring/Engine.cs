using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Threading;

namespace GearScope.Monitoring
{
    /// <summary>
    /// Collection loop on one background thread. What is read depends on what is shown:
    ///   Full    (main window visible)  every 1, 2 or 5 s (Settings.Refresh), all blocks
    ///   Compact (compact bar visible)  same interval, CPU / GPU / RAM / devices / drives
    ///   Tray    (nothing visible)      every 5 s, CPU / GPU / RAM / devices (tray tooltip)
    ///   Game    (full-screen app in front, game mode on) every 5 s, no dashboard-only reads
    /// The music player (widget or dashboard block) keeps its own 1 s media read, except in game.
    /// </summary>
    public sealed class Engine : IDisposable
    {
        public enum ViewMode { Tray = 0, Compact = 1, Full = 2 }

        readonly MainVM _vm;
        readonly Dispatcher _ui;
        readonly HardwareReader _hw = new HardwareReader();
        readonly NetReader _net = new NetReader();
        readonly ProcessReader _proc = new ProcessReader();
        readonly MediaReader _media = new MediaReader();
        public readonly DeviceHub Devices = new DeviceHub();
        public readonly SpotifyService Spotify = new SpotifyService();
        public readonly PingReader Ping = new PingReader();
        /// <summary>The music player widget is on screen (media read every second).</summary>
        public volatile bool PlayerVisible;
        string _ramName;
        Thread _thread;
        volatile bool _run = true;
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly Dictionary<string, DateTime> _due = new Dictionary<string, DateTime>();

        public volatile ViewMode Mode = ViewMode.Full;
        /// <summary>Block ids currently visible on the dashboard.</summary>
        public volatile HashSet<string> Visible = new HashSet<string>();
        public string TrayText { get; private set; } = "GearScope";
        public event Action Ticked;

        public Engine(MainVM vm, Dispatcher ui) { _vm = vm; _ui = ui; }

        public void Start()
        {
            Devices.Start();
            Spotify.Start();
            Ping.Start();
            _thread = new Thread(Loop) { IsBackground = true, Name = "engine", Priority = ThreadPriority.BelowNormal };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        /// <summary>Something changed on screen: read everything now.</summary>
        public void Wake() { _force = true; _wake.Set(); Devices.Wake(); }
        volatile bool _force = true;
        DateTime _nextHw = DateTime.MinValue;

        // ---------------- game mode ----------------
        /// <summary>A full-screen app (game, video...) is in front. Only watched while game mode
        /// or "hide in full screen" is on.</summary>
        public bool FullScreen { get; private set; }
        /// <summary>Raised on the engine thread when <see cref="FullScreen"/> changes.</summary>
        public event Action<bool> FullScreenChanged;
        /// <summary>Process of the full-screen app in front (0: none). Raised on the engine thread
        /// with the pid and its window when it changes.</summary>
        public uint GamePid { get; private set; }
        public event Action<uint, IntPtr> GameChanged;
        /// <summary>The in-game overlay is shown: read every second even in game.</summary>
        public volatile bool OverlayActive;
        /// <summary>The overlay shows the ping: keep the pinger running.</summary>
        public volatile bool OverlayPing;
        /// <summary>A phone shows the PC through HubStation (Core\Remote.cs): read as for the dashboard,
        /// even with every window closed, except in game.</summary>
        public volatile bool PhoneWatching;

        [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        /// <summary>Windows says a full-screen app is in front (QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN), and it is not us.</summary>
        static bool FullScreenAppInFront(out uint pid, out IntPtr hwnd)
        {
            pid = 0; hwnd = IntPtr.Zero;
            try
            {
                if (SHQueryUserNotificationState(out int s) != 0 || (s != 2 && s != 3)) return false;
                hwnd = GetForegroundWindow();
                GetWindowThreadProcessId(hwnd, out pid);
                return pid != 0 && pid != (uint)Environment.ProcessId;
            }
            catch { return false; }
        }

        void CheckGame()
        {
            if (!Due("game", 2)) return;
            var s = Settings.Current;
            bool fs = (s.GameMode || s.HideFullscreen || s.OverlayEnabled) & FullScreenAppInFront(out uint pid, out IntPtr hwnd);
            if (!fs) pid = 0;
            if (pid != GamePid)
            {
                GamePid = pid;
                GameChanged?.Invoke(pid, hwnd);
            }
            if (fs == FullScreen) return;
            FullScreen = fs;
            Log.Write("full screen app " + (fs ? "in front" : "gone"));
            FullScreenChanged?.Invoke(fs);
        }

        bool Due(string key, double seconds)
        {
            var now = DateTime.UtcNow;
            if (_due.TryGetValue(key, out var t) && now < t) return false;
            _due[key] = now.AddSeconds(seconds);
            return true;
        }

        void Post(Action a) => _ui.BeginInvoke(a, DispatcherPriority.Background);

        void Loop()
        {
            _hw.Open();
            string os = OsName();
            Post(() =>
            {
                _vm.Sys.Os = os;
                _vm.Sys.Board = string.IsNullOrEmpty(_hw.BoardName) ? "-" : _hw.BoardName;
                _vm.IsAdmin = Elevation.IsAdmin;
                _vm.Ready.system = true;
            });
            var started = DateTime.UtcNow;
            int procReads = 0;

            while (_run)
            {
                var sw = Stopwatch.StartNew();
                _lapStart = ThreadCpuMs();
                var mode = Mode;
                var vis = Visible;
                bool phone = PhoneWatching;
                CheckGame();
                bool gaming = FullScreen && Settings.Current.GameMode;
                // in game the dashboard is behind the game: only what the tray / kept widgets need
                bool full = mode == ViewMode.Full && !gaming;
                bool player = PlayerVisible;
                bool mediaShown = (player || phone || (full && vis.Contains("media"))) && !gaming;
                int hwEvery = Math.Max(1, Settings.Current.Refresh) * 1000;
                if (((mode == ViewMode.Tray && !phone) || gaming) && !OverlayActive) hwEvery = Math.Max(5000, hwEvery);
                try
                {
                    // between two hardware reads: only the music position, every second
                    bool force = _force;
                    _force = false;
                    if (!force && DateTime.UtcNow < _nextHw)
                    {
                        var m = mediaShown ? ReadMedia() : null;
                        if (m != null) Post(() => _vm.Media.Apply(m));
                        int left = (int)(_nextHw - DateTime.UtcNow).TotalMilliseconds;
                        _wake.WaitOne(Math.Max(100, Math.Min(mediaShown ? 1000 - (int)sw.ElapsedMilliseconds : left, left)));
                        continue;
                    }
                    _nextHw = DateTime.UtcNow.AddMilliseconds(hwEvery - 50);
                    var cpu = _hw.ReadCpu();
                    if (cpu.Load == null) cpu.Load = SystemReaders.CpuLoadFallback();
                    Lap("cpu");
                    var gpu = _hw.ReadGpu();
                    Lap("gpu");
                    var mem = SystemReaders.ReadMemory();
                    _ramName ??= RamInfo.ModulesName();
                    string winRam = mode != ViewMode.Tray && Due("winram", 30) ? RamInfo.WindowsUsage() : null;
                    string ramName = _ramName;
                    var net = _net.Read();
                    Devices.HeadsetInterval = mode == ViewMode.Tray || gaming ? 30 : 3;
                    var devs = Devices.Snapshot();
                    BatteryHistory.Instance.Record(devs.Select(x => x.dev));
                    Ping.Active = (full && vis.Contains("net")) || (phone && !gaming) || (Settings.Current.BarPing && mode != ViewMode.Tray) || (OverlayActive && OverlayPing);
                    var ping = Ping.Snapshot();
                    Lap("mem+net+devices");

                    List<DriveData> drives = null;
                    if ((mode != ViewMode.Tray || phone) && Due("drives", 10)) drives = DriveReader.Read();
                    List<DiskSensor> disks = null;
                    if (full && vis.Contains("disks") && Due("disks", 10)) disks = _hw.ReadDisks();
                    Lap("disks");
                    List<NamedValue> board = null;
                    if (full && vis.Contains("sensors") && Due("board", 5)) board = _hw.ReadBoard();
                    Lap("board");
                    (List<ProcData>, List<ProcData>)? procs = null;
                    if (full && vis.Contains("procs") && Due("procs", 5)) { procs = _proc.Read(_vm.Ram.TotalBytes); procReads++; }
                    bool procsReady = procs != null && (procs.Value.Item1.Count > 0 || procReads >= 2);
                    bool devsReady = devs.Count > 0 || (DateTime.UtcNow - started).TotalSeconds > 6;
                    Lap("procs");
                    MediaData media = null;
                    if (mediaShown) media = ReadMedia();
                    else Spotify.Active = false;
                    Lap("media");
                    if (++_loops % 60 == 0)
                    {
                        Log.Write("perf (ms per 60 loops, thread CPU): " + string.Join(", ", _perf.Select(k => k.Key + "=" + Math.Round(k.Value))));
                        _perf.Clear();
                    }

                    var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
                    TrayText = "CPU " + Math.Round(cpu.Load ?? 0) + "%  GPU " + Math.Round(gpu.Load ?? 0) + "%  RAM "
                               + (mem.Total > 0 ? Math.Round(mem.Used / mem.Total * 100) : 0) + "%"
                               + string.Concat(devs.Where(d => d.dev.Pct >= 0).Take(3)
                                     .Select(d => "\n" + d.dev.Name + " " + d.dev.Pct + "%" + (d.dev.Charging ? " (" + Loc.T("Dev.Charging") + ")" : "")));

                    Post(() =>
                    {
                        _vm.Cpu.Apply(cpu);
                        _vm.Gpu.Apply(gpu);
                        _vm.Ram.ModulesName = ramName;
                        if (winRam != null) _vm.Ram.WindowsUsage = winRam;
                        _vm.Ram.Apply(mem);
                        _vm.Net.ApplyPing(ping);
                        _vm.Net.Apply(net.down, net.up, _net);
                        _vm.ApplyDevices(devs);
                        _vm.Sys.Access = Loc.T(Elevation.IsAdmin ? "Acc.Full" : "Acc.Limited");
                        if (drives != null) _vm.ApplyDrives(drives);
                        if (disks != null) _vm.Disks = disks;
                        if (board != null) _vm.Sys.Sensors = board;
                        if (procs != null) { _vm.TopCpu = procs.Value.Item1; _vm.TopRam = procs.Value.Item2; }
                        if (media != null) _vm.Media.Apply(media);
                        _vm.Sys.Uptime = Fmt.Uptime(up);
                        var rd = _vm.Ready;
                        rd.cpu = rd.gpu = rd.ram = rd.net = true;
                        if (devsReady) rd.devices = true;
                        if (drives != null) rd.disks = true;
                        if (media != null) rd.media = true;
                        if (procsReady) rd.procs = true;
                        if (board != null) rd.sensors = true;
                        Ticked?.Invoke();
                    });
                }
                catch (Exception ex) { Log.Error("engine", ex); }

                int wait = Math.Max(100, (mediaShown ? 1000 : hwEvery) - (int)sw.ElapsedMilliseconds);
                _wake.WaitOne(wait);
            }
        }

        // --- self measurement: CPU time of the engine thread per step, logged every 60 loops ---
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GetThreadTimes(IntPtr h, out long c, out long e, out long k, out long u);
        readonly Dictionary<string, double> _perf = new Dictionary<string, double>();
        double _lapStart;
        int _loops;

        static double ThreadCpuMs()
        {
            GetThreadTimes(GetCurrentThread(), out _, out _, out long k, out long u);
            return (k + u) / 10000.0;
        }

        void Lap(string name)
        {
            double now = ThreadCpuMs();
            _perf[name] = (_perf.TryGetValue(name, out var v) ? v : 0) + (now - _lapStart);
            _lapStart = now;
        }

        MediaData ReadMedia()
        {
            var m = _media.ReadAsync().GetAwaiter().GetResult();
            if (m == null) return null;
            Spotify.Active = m.HasSession && m.IsSpotify;
            if (m.IsSpotify) m.Liked = Spotify.LikedState(m.Title, m.Artist, m.Length.TotalSeconds);
            return m;
        }

        public void MediaCommand(string cmd, double arg = 0)
        {
            var last = _media.Last;
            switch (cmd)
            {
                case "open": _media.OpenSource(); return;
                case "peek": Spotify.Peek(); return;
                case "like":
                    if (last.IsSpotify)
                        _ = Spotify.Toggle(last.Title, last.Artist, last.Length.TotalSeconds).ContinueWith(_ => _wake.Set());
                    break;
                default: _media.Command(cmd, arg); break;
            }
            ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(350); _wake.Set(); });
        }

        public string DumpSensors() => _hw.Dump();

        static string OsName()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                string name = k?.GetValue("ProductName") as string ?? "Windows";
                string disp = k?.GetValue("DisplayVersion") as string ?? "";
                int build = Environment.OSVersion.Version.Build;
                if (build >= 22000) name = name.Replace("Windows 10", "Windows 11");
                return name + " " + disp + " (build " + build + ")";
            }
            catch { return Environment.OSVersion.VersionString; }
        }

        public void Dispose()
        {
            _run = false;
            _wake.Set();
            Devices.Dispose();
            Ping.Dispose();
            try { _thread?.Join(2000); } catch { }
            _hw.Dispose();
        }
    }
}
