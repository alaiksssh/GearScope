using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace GearScope.Monitoring
{
    public class MediaData
    {
        public bool HasSession;
        public string Title = "", Artist = "", Source = "", Aumid = "";
        public bool Playing, IsSpotify;
        public TimeSpan Position, Length;
        public byte[] Cover;
        public bool CoverChanged;
        /// <summary>Main vivid color of the cover (null: none yet).</summary>
        public Color? CoverColor;
        /// <summary>-1 = not supported by the source, 0 / 1.</summary>
        public int Shuffle = -1;
        /// <summary>-1 = not supported, 0 off, 1 all, 2 one.</summary>
        public int Repeat = -1;
        /// <summary>1 liked, 0 no, -1 Spotify not connected, -2 limit reached.</summary>
        public int Liked = -1;
    }

    /// <summary>Now playing, through the Windows media controls (Spotify, browsers, apps...).</summary>
    public sealed class MediaReader
    {
        GlobalSystemMediaTransportControlsSessionManager _mgr;
        string _lastKey = "", _lastSource = "", _title = "", _artist = "";
        DateTime _propsAt = DateTime.MinValue;
        byte[] _cover;
        Color? _coverColor;
        bool _busy;
        public MediaData Last { get; private set; } = new MediaData();

        async Task<GlobalSystemMediaTransportControlsSession> Session()
        {
            _mgr ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            return _mgr.GetCurrentSession();
        }

        public async Task<MediaData> ReadAsync()
        {
            var d = new MediaData();
            if (_busy) return null;
            _busy = true;
            try
            {
                var s = await Session();
                if (s == null) { _lastKey = ""; _cover = null; _coverColor = null; Last = d; return d; }
                d.HasSession = true;
                d.Aumid = s.SourceAppUserModelId ?? "";
                d.Source = SourceName(d.Aumid);
                d.IsSpotify = d.Aumid.Contains("spotify", StringComparison.OrdinalIgnoreCase);
                var pi = s.GetPlaybackInfo();
                d.Playing = pi?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                if (pi?.IsShuffleActive != null) d.Shuffle = pi.IsShuffleActive.Value ? 1 : 0;
                if (pi?.AutoRepeatMode != null)
                    d.Repeat = pi.AutoRepeatMode.Value == MediaPlaybackAutoRepeatMode.Track ? 2 : pi.AutoRepeatMode.Value == MediaPlaybackAutoRepeatMode.List ? 1 : 0;
                var tl = s.GetTimelineProperties();
                if (tl != null)
                {
                    d.Length = tl.EndTime - tl.StartTime;
                    d.Position = tl.Position - tl.StartTime;
                    if (d.Playing && tl.LastUpdatedTime.Year > 2000)
                    {
                        var drift = DateTimeOffset.Now - tl.LastUpdatedTime;
                        if (drift > TimeSpan.Zero && drift < TimeSpan.FromHours(3)) d.Position += drift;
                    }
                    if (d.Length > TimeSpan.Zero && d.Position > d.Length) d.Position = d.Length;
                    if (d.Position < TimeSpan.Zero) d.Position = TimeSpan.Zero;
                }

                // title / artist / cover: every 2 s (the timeline above is cheap and read every second)
                bool sameApp = d.Source == _lastSource;
                _lastSource = d.Source;
                if (!(sameApp && _lastKey != "" && (DateTime.UtcNow - _propsAt).TotalSeconds < 2))
                {
                    _propsAt = DateTime.UtcNow;
                    var props = await s.TryGetMediaPropertiesAsync();
                    if (props != null)
                    {
                        _title = props.Title ?? "";
                        _artist = string.IsNullOrEmpty(props.Artist) ? props.AlbumArtist ?? "" : props.Artist;
                        string key = d.Source + "|" + _title + "|" + _artist;
                        if (key != _lastKey || (_cover == null && props.Thumbnail != null))
                        {
                            _lastKey = key;
                            _cover = await ReadThumb(props.Thumbnail);
                            _coverColor = _cover != null ? CoverColor(_cover) : null;
                            d.CoverChanged = true;
                        }
                    }
                }
                d.Title = _title;
                d.Artist = _artist;
                d.Cover = _cover;
                d.CoverColor = _coverColor;
                Last = d;
            }
            catch (Exception ex) { Log.Error("media", ex); }
            finally { _busy = false; }
            return d;
        }

        static async Task<byte[]> ReadThumb(IRandomAccessStreamReference r)
        {
            if (r == null) return null;
            try
            {
                using var st = await r.OpenReadAsync();
                if (st.Size == 0 || st.Size > 20_000_000) return null;
                using var reader = new DataReader(st);
                await reader.LoadAsync((uint)st.Size);
                var bytes = new byte[st.Size];
                reader.ReadBytes(bytes);
                return bytes.Length < 100 ? null : bytes;
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- cover color
        static void ToHsl(byte r8, byte g8, byte b8, out double h, out double s, out double l)
        {
            double r = r8 / 255d, g = g8 / 255d, b = b8 / 255d;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2;
            h = 0; s = 0;
            if (max == min) return;
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
        }

        static Color FromHsl(double h, double s, double l)
        {
            double c = (1 - Math.Abs(2 * l - 1)) * s, hp = h / 60, x = c * (1 - Math.Abs(hp % 2 - 1));
            double r = 0, g = 0, b = 0;
            switch ((int)Math.Floor(hp) % 6)
            {
                case 0: r = c; g = x; break;
                case 1: r = x; g = c; break;
                case 2: g = c; b = x; break;
                case 3: g = x; b = c; break;
                case 4: r = x; b = c; break;
                default: r = c; b = x; break;
            }
            double m = l - c / 2;
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        /// <summary>Dominant vivid hue of the cover (24 hue buckets weighted by saturation), or its main gray tone.</summary>
        static Color? CoverColor(byte[] bytes)
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 32;
                bi.DecodePixelHeight = 32;
                bi.StreamSource = new MemoryStream(bytes);
                bi.EndInit();
                bi.Freeze();
                var src = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
                int w = src.PixelWidth, h = src.PixelHeight;
                var px = new byte[w * h * 4];
                src.CopyPixels(px, w * 4, 0);
                double[] W = new double[24], R = new double[24], G = new double[24], B = new double[24];
                int nDark = 0, nMid = 0, nLight = 0;
                double sDark = 0, sMid = 0, sLight = 0;
                for (int i = 0; i < px.Length; i += 4)
                {
                    byte bb = px[i], gg = px[i + 1], rr = px[i + 2];
                    ToHsl(rr, gg, bb, out double hue, out double sat, out double lum);
                    if (lum < 0.35) { nDark++; sDark += lum; } else if (lum > 0.65) { nLight++; sLight += lum; } else { nMid++; sMid += lum; }
                    if (sat < 0.25 || lum < 0.12 || lum > 0.92) continue;
                    double wt = sat * (1 - Math.Abs(lum - 0.5) * 1.6);
                    if (wt <= 0) continue;
                    int k = (int)Math.Floor(hue / 15) % 24;
                    W[k] += wt; R[k] += rr * wt; G[k] += gg * wt; B[k] += bb * wt;
                }
                int best = -1;
                double bestScore = 0, total = 0;
                for (int i = 0; i < 24; i++)
                {
                    total += W[i];
                    double score = W[i] + 0.5 * (W[(i + 23) % 24] + W[(i + 1) % 24]);
                    if (score > bestScore) { bestScore = score; best = i; }
                }
                if (best >= 0 && total > 15)
                {
                    double sw = 0, sr = 0, sg = 0, sb = 0;
                    foreach (int j in new[] { (best + 23) % 24, best, (best + 1) % 24 }) { sw += W[j]; sr += R[j]; sg += G[j]; sb += B[j]; }
                    ToHsl((byte)(sr / sw), (byte)(sg / sw), (byte)(sb / sw), out double hh, out double ss, out double ll);
                    return FromHsl(hh, Math.Max(0.55, ss), Math.Min(0.72, Math.Max(0.6, ll)));
                }
                double lumG;
                if (nDark >= nMid && nDark >= nLight) lumG = Math.Min(0.36, Math.Max(0.30, sDark / Math.Max(1, nDark)));
                else if (nLight >= nMid) lumG = Math.Min(0.95, Math.Max(0.85, sLight / Math.Max(1, nLight)));
                else lumG = Math.Min(0.70, Math.Max(0.45, sMid / Math.Max(1, nMid)));
                return FromHsl(0, 0, lumG);
            }
            catch { return null; }
        }

        static string SourceName(string aumid)
        {
            string a = (aumid ?? "").ToLowerInvariant();
            if (a.Contains("spotify")) return "Spotify";
            if (a.Contains("deezer")) return "Deezer";
            if (a.Contains("msedge")) return "Microsoft Edge";
            if (a.Contains("chrome")) return "Google Chrome";
            if (a.Contains("firefox") || a.Contains("308046b0af4a39cb")) return "Firefox";
            if (a.Contains("opera")) return "Opera";
            if (a.Contains("brave")) return "Brave";
            if (a.Contains("vivaldi")) return "Vivaldi";
            if (a.Contains("discord")) return "Discord";
            if (a.Contains("zunemusic") || a.Contains("media player")) return "Media Player";
            if (a.Contains("vlc")) return "VLC";
            if (a.Contains("applemusic") || a.Contains("itunes")) return "Apple Music";
            if (a.Contains("tidal")) return "TIDAL";
            string n = aumid ?? "";
            int bang = n.IndexOf('!');
            if (bang > 0) n = n.Substring(0, bang);
            n = n.Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
            int us = n.IndexOf('_');
            if (us > 0) n = n.Substring(0, us);
            int sl = n.LastIndexOf('\\');
            if (sl >= 0) n = n.Substring(sl + 1);
            int dot = n.LastIndexOf('.');
            if (dot >= 0 && dot < n.Length - 1) n = n.Substring(dot + 1);
            return n;
        }

        // ---------------------------------------------------------------- commands
        public async void Command(string cmd, double arg = 0)
        {
            try
            {
                var s = await Session();
                if (s == null) return;
                var tl = s.GetTimelineProperties();
                var pos = Last.Position;
                switch (cmd)
                {
                    case "prev":
                        // more than 3 s in: back to the start, else previous track
                        if (pos.TotalSeconds > 3 && tl != null) await s.TryChangePlaybackPositionAsync(tl.StartTime.Ticks);
                        else await s.TrySkipPreviousAsync();
                        break;
                    case "toggle": await s.TryTogglePlayPauseAsync(); break;
                    case "next": await s.TrySkipNextAsync(); break;
                    case "seek":
                        if (tl != null && Last.Length > TimeSpan.Zero)
                            await s.TryChangePlaybackPositionAsync((tl.StartTime + TimeSpan.FromTicks((long)(Last.Length.Ticks * Math.Max(0, Math.Min(1, arg))))).Ticks);
                        break;
                    case "fwd":
                    case "back":
                        if (tl != null)
                        {
                            var t = pos + TimeSpan.FromSeconds(cmd == "fwd" ? 5 : -5);
                            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
                            if (Last.Length > TimeSpan.Zero && t > Last.Length) t = Last.Length;
                            await s.TryChangePlaybackPositionAsync((tl.StartTime + t).Ticks);
                        }
                        break;
                    case "shuffle":
                        if (Last.Shuffle >= 0) await s.TryChangeShuffleActiveAsync(Last.Shuffle == 0);
                        break;
                    case "repeat":
                        if (Last.Repeat >= 0)
                        {
                            var next = Last.Repeat == 0 ? MediaPlaybackAutoRepeatMode.List : Last.Repeat == 1 ? MediaPlaybackAutoRepeatMode.Track : MediaPlaybackAutoRepeatMode.None;
                            await s.TryChangeAutoRepeatModeAsync(next);
                        }
                        break;
                }
            }
            catch (Exception ex) { Log.Error("media cmd", ex); }
        }

        // ---------------------------------------------------------------- open the source
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void SwitchToThisWindow(IntPtr h, bool alt);

        public static void ShowAppWindow(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            if (IsIconic(h)) ShowWindow(h, 9);
            uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero), me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            BringWindowToTop(h);
            SetForegroundWindow(h);
            if (attached) AttachThreadInput(me, fgThread, false);
            if (GetForegroundWindow() != h) SwitchToThisWindow(h, true);
        }

        static readonly string[] Browsers = { "chrome", "msedge", "firefox", "opera", "brave", "vivaldi" };

        static string ProcessOf(string aumid)
        {
            string a = aumid.ToLowerInvariant();
            if (a.Contains("spotify")) return "Spotify";
            if (a.Contains("msedge") || a.Contains("microsoftedge")) return "msedge";
            if (a.Contains("chrome")) return "chrome";
            if (a.Contains("firefox") || a.Contains("308046b0af4a39cb")) return "firefox";
            foreach (var b in new[] { "opera", "brave", "vivaldi" }) if (a.Contains(b)) return b;
            if (a.Contains("discord")) return "Discord";
            if (a.Contains("deezer")) return "Deezer";
            if (a.EndsWith(".exe")) return Path.GetFileNameWithoutExtension(aumid);
            return "";
        }

        /// <summary>Brings the media source to the front: its window, or the browser tab that plays it.</summary>
        public void OpenSource()
        {
            var d = Last;
            if (!d.HasSession) return;
            Task.Run(() =>
            {
                try
                {
                    string proc = ProcessOf(d.Aumid);
                    if (Browsers.Contains(proc) && SelectBrowserTab(proc, d.Title)) return;
                    if (proc != "")
                    {
                        var p = Process.GetProcessesByName(proc).FirstOrDefault(x => x.MainWindowHandle != IntPtr.Zero);
                        if (p != null) { ShowAppWindow(p.MainWindowHandle); return; }
                    }
                    if (d.IsSpotify) { Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true }); return; }
                    // Deezer desktop in the tray (no main window): its own link opens it
                    if (proc == "Deezer") { Process.Start(new ProcessStartInfo("deezer://www.deezer.com") { UseShellExecute = true }); return; }
                    if (d.Aumid.Contains('!')) Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + d.Aumid) { UseShellExecute = false });
                }
                catch (Exception ex) { Log.Error("open source", ex); }
            });
        }

        static bool SelectBrowserTab(string proc, string title)
        {
            var pids = Process.GetProcessesByName(proc).Select(p => p.Id).ToHashSet();
            if (pids.Count == 0) return false;
            string want = SpotifyService.Key(title);
            IntPtr first = IntPtr.Zero;
            var A = System.Windows.Automation.AutomationElement.RootElement;
            var tabCond = new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ControlTypeProperty,
                                                                          System.Windows.Automation.ControlType.TabItem);
            foreach (System.Windows.Automation.AutomationElement w in A.FindAll(System.Windows.Automation.TreeScope.Children, System.Windows.Automation.Condition.TrueCondition))
            {
                try
                {
                    if (!pids.Contains(w.Current.ProcessId)) continue;
                    var hwnd = new IntPtr(w.Current.NativeWindowHandle);
                    if (first == IntPtr.Zero) first = hwnd;
                    if (want == "") continue;
                    foreach (System.Windows.Automation.AutomationElement tab in w.FindAll(System.Windows.Automation.TreeScope.Descendants, tabCond))
                    {
                        string name = SpotifyService.Key(tab.Current.Name);
                        if (name == "" || !name.Contains(want)) continue;
                        try { ((System.Windows.Automation.SelectionItemPattern)tab.GetCurrentPattern(System.Windows.Automation.SelectionItemPattern.Pattern)).Select(); }
                        catch { try { ((System.Windows.Automation.InvokePattern)tab.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)).Invoke(); } catch { } }
                        ShowAppWindow(hwnd);
                        return true;
                    }
                }
                catch { }
            }
            if (first != IntPtr.Zero) { ShowAppWindow(first); return true; }
            return false;
        }
    }
}
