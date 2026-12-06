using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GearScope.Monitoring
{
    public class DeviceState
    {
        public string Key, Name, Kind, Source;
        /// <summary>-1 = offline / unknown.</summary>
        public int Pct = -1;
        public bool Charging;
        /// <summary>Hours left computed by the vendor software (G HUB "mileage"), 0 = none.</summary>
        public double Hours;
        public DateTime Updated = DateTime.MinValue;
        public DateTime Asked = DateTime.MinValue;

        public DeviceState Clone() => (DeviceState)MemberwiseClone();
    }

    static class DeviceKinds
    {
        public static string Guess(string name, string type = null)
        {
            string s = ((type ?? "") + " " + (name ?? "")).ToLowerInvariant();
            if (Regex.IsMatch(s, "mouse|superlight|g pro wireless|g502|g305|g703|g903|g705|mx master|mx anywhere|viper|deathadder|basilisk|aerox|rival")) return "mouse";
            if (Regex.IsMatch(s, "headset|headphone|arctis|nova|g733|g535|g435|pro x 2|astro|cloud|barracuda|blackshark|airpods|buds|wh-|wf-|earbuds|casque")) return "headset";
            if (Regex.IsMatch(s, "keyboard|g915|g715|g613|keys|mx mechanical|apex|clavier")) return "keyboard";
            if (Regex.IsMatch(s, "controller|gamepad|xbox|dualsense|dualshock|manette")) return "controller";
            return "other";
        }

        public static string Clean(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) return "";
            n = Regex.Replace(n, @"\s+(Hands-Free( AG)?( Audio)?|Avrcp Transport|Stereo|Audio)$", "", RegexOptions.IgnoreCase);
            return n.Trim();
        }
    }

    // ------------------------------------------------------------------
    //  Logitech G HUB: persistent websocket ws://localhost:9010
    // ------------------------------------------------------------------
    public sealed class GHubClient : IDisposable
    {
        readonly ConcurrentDictionary<string, DeviceState> _devices = new ConcurrentDictionary<string, DeviceState>();
        readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        CancellationTokenSource _cts;
        public string Status { get; private set; } = "starting";
        public bool Running => Process.GetProcessesByName("lghub_agent").Length > 0 || Process.GetProcessesByName("lghub").Length > 0;

        public void Start()
        {
            _cts = new CancellationTokenSource();
            Task.Run(() => Loop(_cts.Token));
        }

        public List<DeviceState> Snapshot() => _devices.Values.Select(d => d.Clone()).ToList();

        async Task Loop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Session(ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { Status = "G HUB not reachable (" + ex.Message + ")"; }
                _devices.Clear();
                try { await Task.Delay(10000, ct); } catch { return; }
            }
        }

        async Task Send(ClientWebSocket ws, string text, CancellationToken ct)
        {
            await _sendLock.WaitAsync(ct);
            try
            {
                if (ws.State != WebSocketState.Open) return;
                var bytes = Encoding.UTF8.GetBytes(text);
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
            }
            finally { _sendLock.Release(); }
        }

        static async Task<string> Receive(ClientWebSocket ws, CancellationToken ct)
        {
            var buf = new byte[65536];
            using var ms = new MemoryStream();
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buf, 0, r.Count);
            } while (!r.EndOfMessage);
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        static string Get(string path) => "{\"msgId\":\"\",\"verb\":\"GET\",\"path\":\"" + path + "\"}";
        static string Sub(string path) => "{\"msgId\":\"\",\"verb\":\"SUBSCRIBE\",\"path\":\"" + path + "\"}";

        async Task Session(CancellationToken ct)
        {
            using var ws = new ClientWebSocket();
            ws.Options.AddSubProtocol("json");
            try { ws.Options.SetRequestHeader("Origin", "file://"); } catch { }
            using (var c = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                c.CancelAfter(4000);
                await ws.ConnectAsync(new Uri("ws://localhost:9010"), c.Token);
            }
            Status = "connected";
            await Send(ws, Get("/devices/list"), ct);
            await Send(ws, Sub("/battery/state/changed"), ct);
            await Send(ws, Sub("/devices/state/changed"), ct);

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var refresher = Task.Run(async () =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        await Task.Delay(30000, stop.Token);
                        await Send(ws, Get("/devices/list"), stop.Token);
                        foreach (var d in _devices.Values)
                        {
                            // no answer to two battery requests in a row: device is off
                            if (d.Updated < d.Asked && (DateTime.UtcNow - d.Updated).TotalSeconds > 75) d.Pct = -1;
                            d.Asked = DateTime.UtcNow;
                            await Send(ws, Get("/battery/" + d.Key.Substring(5) + "/state"), stop.Token);
                        }
                    }
                }
                catch { }
            });

            try
            {
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    string msg = await Receive(ws, ct);
                    if (msg == null) break;
                    try { await Handle(ws, msg, ct); } catch (Exception ex) { Log.Error("ghub msg", ex); }
                }
            }
            finally { stop.Cancel(); }
            Status = "disconnected";
        }

        async Task Handle(ClientWebSocket ws, string msg, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(msg);
            var root = doc.RootElement;
            string path = root.TryGetProperty("path", out var pe) ? pe.GetString() ?? "" : "";
            if (!root.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object)
            {
                if (path.StartsWith("/devices/state")) await Send(ws, Get("/devices/list"), ct);
                return;
            }

            if (p.TryGetProperty("deviceInfos", out var infos) && infos.ValueKind == JsonValueKind.Array)
            {
                var seen = new HashSet<string>();
                foreach (var dev in infos.EnumerateArray())
                {
                    bool battery = dev.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Object
                                   && caps.TryGetProperty("hasBatteryStatus", out var hb) && hb.ValueKind == JsonValueKind.True;
                    if (!battery) continue;
                    string id = Str(dev, "id");
                    if (string.IsNullOrEmpty(id)) continue;
                    string name = Str(dev, "displayName");
                    if (string.IsNullOrEmpty(name)) name = Str(dev, "extendedDisplayName");
                    string type = Str(dev, "deviceType");
                    seen.Add(id);
                    bool isNew = !_devices.ContainsKey(id);
                    var d = _devices.GetOrAdd(id, _ => new DeviceState
                    {
                        Key = "ghub:" + id, Source = "Logitech G HUB", Kind = DeviceKinds.Guess(name, type)
                    });
                    d.Name = DeviceKinds.Clean(name);
                    if (isNew)
                    {
                        d.Asked = DateTime.UtcNow;
                        await Send(ws, Get("/battery/" + id + "/state"), ct);
                    }
                }
                foreach (var k in _devices.Keys.ToList()) if (!seen.Contains(k)) _devices.TryRemove(k, out _);
                return;
            }

            bool isBattery = p.TryGetProperty("percentage", out _)
                             || (p.TryGetProperty("@type", out var t) && (t.GetString() ?? "").Contains("Battery"));
            if (isBattery)
            {
                string id = Str(p, "deviceId");
                if (string.IsNullOrEmpty(id) && path.StartsWith("/battery/")) id = path.Split('/')[2];
                if (id == null || !_devices.TryGetValue(id, out var d)) return;
                if (p.TryGetProperty("percentage", out var pct) && pct.ValueKind == JsonValueKind.Number)
                    d.Pct = Math.Max(0, Math.Min(100, (int)Math.Round(pct.GetDouble())));
                d.Charging = p.TryGetProperty("charging", out var ch) && ch.ValueKind == JsonValueKind.True;
                d.Hours = p.TryGetProperty("mileage", out var mi) && mi.ValueKind == JsonValueKind.Number ? mi.GetDouble() : 0;
                d.Updated = DateTime.UtcNow;
            }
        }

        static string Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        public void Dispose() { try { _cts?.Cancel(); } catch { } }
    }

    // ------------------------------------------------------------------
    //  HeadsetControl (SteelSeries, Corsair, HyperX, Logitech headsets...)
    // ------------------------------------------------------------------
    /// <summary>
    /// Guesses charging from the battery level, for headsets whose answer never says it: the
    /// Arctis Nova 5 gives BATTERY_AVAILABLE on the cable too (headsetcontrol 4.3.0, seen on
    /// 2026-12-06 while it went from 63 to 72 %). A level 2 points above its lowest since the last
    /// drop means charging; any drop, or 15 minutes without a rise below 100 %, ends it.
    /// </summary>
    public sealed class ChargeGuess
    {
        static readonly TimeSpan Stall = TimeSpan.FromMinutes(15);
        int _low = -1, _prev = -1;
        DateTime _rise;
        public bool Charging { get; private set; }

        public bool Update(int level, bool saysCharging, DateTime now)
        {
            if (level < 0) return Charging = saysCharging;
            if (saysCharging) { Charging = true; _rise = now; }
            else if (Charging)
            {
                if (level > _prev) _rise = now;
                else if (level < _prev || (level < 100 && now - _rise > Stall)) { Charging = false; _low = level; }
            }
            else
            {
                _low = _low < 0 ? level : Math.Min(_low, level);
                if (level >= _low + 2) { Charging = true; _rise = now; }
            }
            _prev = level;
            return Charging;
        }
    }

    public static class HeadsetControlReader
    {
        public static string Status = "";
        static readonly Dictionary<string, ChargeGuess> Guesses = new Dictionary<string, ChargeGuess>();

        public static List<DeviceState> Read()
        {
            var list = new List<DeviceState>();
            string exe = Paths.Tool("headsetcontrol.exe");
            if (!File.Exists(exe)) { Status = "headsetcontrol.exe missing"; return list; }
            string text;
            try
            {
                var psi = new ProcessStartInfo(exe, "-b -o json")
                {
                    CreateNoWindow = true, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using var p = Process.Start(psi);
                var outTask = p.StandardOutput.ReadToEndAsync();
                p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } Status = "timeout"; return list; }
                text = outTask.Result;
            }
            catch (Exception ex) { Status = ex.Message; return list; }
            if (string.IsNullOrWhiteSpace(text)) { Status = "no output"; return list; }
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (!doc.RootElement.TryGetProperty("devices", out var devs) || devs.ValueKind != JsonValueKind.Array) return list;
                foreach (var d in devs.EnumerateArray())
                {
                    string product = d.TryGetProperty("product", out var pr) ? pr.GetString() : null;
                    string device = d.TryGetProperty("device", out var dv) ? dv.GetString() : null;
                    string vendor = d.TryGetProperty("vendor", out var ve) ? ve.GetString() : null;
                    string name = !string.IsNullOrWhiteSpace(device) ? device : product;
                    if (!string.IsNullOrWhiteSpace(vendor) && name != null && !name.StartsWith(vendor, StringComparison.OrdinalIgnoreCase))
                        name = vendor + " " + name;
                    var s = new DeviceState
                    {
                        Key = "hsc:" + (product ?? name), Name = DeviceKinds.Clean(name), Kind = "headset",
                        Source = "HeadsetControl", Updated = DateTime.UtcNow
                    };
                    if (d.TryGetProperty("battery", out var b) && b.ValueKind == JsonValueKind.Object)
                    {
                        string st = b.TryGetProperty("status", out var bs) ? bs.GetString() : "";
                        int level = b.TryGetProperty("level", out var lv) && lv.ValueKind == JsonValueKind.Number ? lv.GetInt32() : -1;
                        if (st == "BATTERY_AVAILABLE" || st == "BATTERY_CHARGING")
                        {
                            s.Pct = Math.Min(100, level);
                            if (!Guesses.TryGetValue(s.Key, out var guess)) Guesses[s.Key] = guess = new ChargeGuess();
                            s.Charging = guess.Update(s.Pct, st == "BATTERY_CHARGING", DateTime.UtcNow);
                        }
                    }
                    list.Add(s);
                }
                Status = "ok";
            }
            catch (Exception ex) { Status = "bad json: " + ex.Message; }
            return list;
        }
    }

    // ------------------------------------------------------------------
    //  Bluetooth devices: battery level reported to Windows
    //  (DEVPKEY_Bluetooth_Battery {104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2)
    // ------------------------------------------------------------------
    public static class BluetoothBatteryReader
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type,
            byte[] buffer, int size, out int required, int flags);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        const int DIGCF_PRESENT = 0x2, DIGCF_ALLCLASSES = 0x4;
        static DEVPROPKEY BatteryKey = new DEVPROPKEY { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };
        static DEVPROPKEY FriendlyKey = new DEVPROPKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
        static DEVPROPKEY DescKey = new DEVPROPKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 2 };

        public static List<DeviceState> Read()
        {
            var found = new Dictionary<string, DeviceState>(StringComparer.OrdinalIgnoreCase);
            foreach (var en in new[] { "BTHENUM", "BTHLE", "BTHLEDevice" })
            {
                IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, en, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
                if (set == IntPtr.Zero || set == new IntPtr(-1)) continue;
                try
                {
                    var data = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
                    {
                        var buf = new byte[4];
                        if (!SetupDiGetDevicePropertyW(set, ref data, ref BatteryKey, out _, buf, buf.Length, out _, 0)) continue;
                        int pct = buf[0];
                        if (pct > 100) continue;
                        string name = StringProp(set, ref data, FriendlyKey) ?? StringProp(set, ref data, DescKey);
                        name = DeviceKinds.Clean(name);
                        if (string.IsNullOrEmpty(name) || name.Contains("GATT", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!found.ContainsKey(name))
                            found[name] = new DeviceState
                            {
                                Key = "bt:" + name, Name = name, Kind = DeviceKinds.Guess(name), Source = "Bluetooth",
                                Pct = pct, Updated = DateTime.UtcNow
                            };
                    }
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
            }
            return found.Values.ToList();
        }

        static string StringProp(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
        {
            var buf = new byte[512];
            if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buf, buf.Length, out int req, 0)) return null;
            return Encoding.Unicode.GetString(buf, 0, Math.Max(0, req - 2)).TrimEnd('\0');
        }
    }

    // ------------------------------------------------------------------
    //  Battery time estimation (port of the Rainmeter collector):
    //  measured 1 % steps of the current session, blended with the learned
    //  rate (or the announced battery life) until 3 steps are measured.
    // ------------------------------------------------------------------
    public sealed class BatteryEstimator
    {
        class Session
        {
            public string Mode { get; set; }
            public int L { get; set; }
            public DateTime T { get; set; }
            public bool Anchored { get; set; }
            public int LastL { get; set; }
            public DateTime LastT { get; set; }
            public int Cur { get; set; }
            public DateTime Seen { get; set; }
        }
        class Learned { public double Dis { get; set; } public double Chg { get; set; } }
        class Store
        {
            public Dictionary<string, Session> Sessions { get; set; } = new Dictionary<string, Session>();
            public Dictionary<string, Learned> Learn { get; set; } = new Dictionary<string, Learned>();
        }

        static readonly Dictionary<string, double> KnownRated = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["SUPERLIGHT 2"] = 95, ["SUPERLIGHT"] = 70, ["G PRO WIRELESS"] = 60, ["G305"] = 250, ["G502 X"] = 130,
            ["Arctis Nova 5"] = 60, ["Arctis Nova 7"] = 38, ["Arctis Nova Pro"] = 22, ["Arctis 7"] = 24, ["Arctis 9"] = 20,
            ["G733"] = 29, ["G535"] = 33, ["PRO X 2"] = 50,
        };

        Store _s = new Store();
        DateTime _saved = DateTime.MinValue;
        string FilePath => Path.Combine(Paths.DataDir, "battery.json");

        public BatteryEstimator()
        {
            try
            {
                if (File.Exists(FilePath)) _s = JsonSerializer.Deserialize<Store>(File.ReadAllText(FilePath)) ?? new Store();
            }
            catch { _s = new Store(); }
        }

        void Save()
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(_s)); } catch { }
            _saved = DateTime.UtcNow;
        }

        double Rated(string name)
        {
            if (name == null) return 0;
            if (Settings.Current.RatedHours.TryGetValue(name, out var h)) return h;
            // letters and digits only: "Arctis Nova (5/5X)" matches "Arctis Nova 5"
            string n = Norm(name);
            foreach (var kv in KnownRated.OrderByDescending(k => k.Key.Length))
                if (n.Contains(Norm(kv.Key))) return kv.Value;
            return 0;
        }

        static string Norm(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        void Close(string key)
        {
            if (!_s.Sessions.TryGetValue(key, out var e) || !e.Anchored) return;
            int steps = Math.Abs(e.L - e.LastL);
            double h = (e.LastT - e.T).TotalHours;
            if (steps < 3 || h <= 0) return;
            double rate = steps / h;
            if (!_s.Learn.TryGetValue(key, out var l)) _s.Learn[key] = l = new Learned();
            if (e.Mode == "chg") l.Chg = l.Chg > 0 ? 0.6 * l.Chg + 0.4 * rate : rate;
            else l.Dis = l.Dis > 0 ? 0.6 * l.Dis + 0.4 * rate : rate;
        }

        /// <summary>Expected speed (% per hour) before the current session is measured:
        /// 7-day history, else learned rate, else G HUB's own estimate, else announced battery life.</summary>
        double Prior(DeviceState d, string mode)
        {
            double hist = BatteryHistory.Instance.Rate(d.Name, mode == "chg");
            if (hist > 0) return hist;
            _s.Learn.TryGetValue(d.Key, out var l);
            double learned = mode == "chg" ? (l?.Chg ?? 0) : (l?.Dis ?? 0);
            if (learned > 0 || mode == "chg") return learned;
            if (d.Hours > 0 && d.Pct > 0) return d.Pct / d.Hours;
            double r = Rated(d.Name);
            return r > 0 ? 100 / r : 0;
        }

        static double Rate(Session e, double prior)
        {
            double meas = 0; int steps = 0;
            if (e.Anchored)
            {
                steps = Math.Abs(e.L - e.LastL);
                double h = (e.LastT - e.T).TotalHours;
                if (steps >= 1 && h > 0)
                {
                    meas = steps / h;
                    double since = (DateTime.UtcNow - e.LastT).TotalHours;
                    if (since > h / steps) meas = steps / (h + since);
                }
            }
            if (meas > 0 && prior > 0) { double w = Math.Min(1, steps / 3.0); return w * meas + (1 - w) * prior; }
            return meas > 0 ? meas : prior;
        }

        /// <summary>Returns the time line ("Time left ~ 97h", "Full in ~ 1h20"...) and the
        /// battery life line ("Battery life ~ 95h  ·  1%/57min"), both from the measured speed.</summary>
        public (string time, string life) Estimate(DeviceState d)
        {
            if (d.Pct < 0) return ("", "");
            var now = DateTime.UtcNow;
            string mode = d.Charging ? "chg" : "dis";
            _s.Sessions.TryGetValue(d.Key, out var e);
            bool reset = e == null || e.Mode != mode || (now - e.Seen).TotalMinutes > 10;
            if (!reset && mode == "dis" && d.Pct > e.Cur + 1) reset = true;
            if (!reset && mode == "chg" && d.Pct < e.Cur - 1) reset = true;
            if (reset)
            {
                Close(d.Key);
                e = new Session { Mode = mode, L = d.Pct, T = now, LastL = d.Pct, LastT = now, Cur = d.Pct, Seen = now };
                _s.Sessions[d.Key] = e;
                Save();
            }
            else
            {
                e.Seen = now;
                bool moved = (mode == "dis" && d.Pct < e.Cur) || (mode == "chg" && d.Pct > e.Cur);
                if (moved)
                {
                    if (!e.Anchored) { e.Anchored = true; e.L = d.Pct; e.T = now; }
                    e.LastL = d.Pct; e.LastT = now; e.Cur = d.Pct;
                    Save();
                }
                else if ((now - _saved).TotalMinutes >= 2) Save();
            }
            double rate = Rate(e, Prior(d, mode));
            string time;
            if (mode == "chg")
                time = d.Pct >= 100 ? Loc.T("Bat.Full")
                     : rate > 0 ? Loc.F("Bat.FullIn", Fmt.Duration((100 - d.Pct) / rate)) : Loc.T("Bat.FullEst");
            else
                time = rate > 0 ? Loc.F("Bat.Left", Fmt.Duration(d.Pct / rate)) : Loc.T("Bat.LeftEst");
            double dis = mode == "dis" ? rate : Prior(d, "dis");
            string life = dis > 0 ? Loc.F("Bat.Life", Fmt.Duration(100 / dis)) : Loc.T("Bat.LifeEst");
            if (rate > 0 && !(mode == "chg" && d.Pct >= 100))
                life += "  ·  " + Loc.F(mode == "chg" ? "Bat.Gain" : "Bat.Drain", Fmt.Duration(1 / rate));
            return (time, life);
        }
    }

    /// <summary>All wireless device sources, polled on their own thread.</summary>
    public sealed class DeviceHub : IDisposable
    {
        readonly GHubClient _ghub = new GHubClient();
        readonly BatteryEstimator _est = new BatteryEstimator();
        readonly object _gate = new object();
        List<DeviceState> _hsc = new List<DeviceState>();
        List<DeviceState> _bt = new List<DeviceState>();
        Thread _thread;
        volatile bool _run = true;
        /// <summary>Seconds between HeadsetControl reads (3 when visible, 30 in background).</summary>
        public volatile int HeadsetInterval = 3;
        readonly ManualResetEventSlim _wake = new ManualResetEventSlim(false);

        public void Start()
        {
            _ghub.Start();
            _thread = new Thread(Loop) { IsBackground = true, Name = "devices", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public void Wake() => _wake.Set();

        void Loop()
        {
            DateTime nextHsc = DateTime.MinValue, nextBt = DateTime.MinValue;
            while (_run)
            {
                var now = DateTime.UtcNow;
                if (now >= nextHsc)
                {
                    var r = HeadsetControlReader.Read();
                    lock (_gate) _hsc = r;
                    nextHsc = DateTime.UtcNow.AddSeconds(HeadsetInterval);
                }
                if (now >= nextBt)
                {
                    try { var r = BluetoothBatteryReader.Read(); lock (_gate) _bt = r; } catch (Exception ex) { Log.Error("bt", ex); }
                    nextBt = DateTime.UtcNow.AddSeconds(60);
                }
                _wake.Wait(1000);
                _wake.Reset();
            }
        }

        /// <summary>Current devices with their estimate text. Call from one thread only.</summary>
        public List<(DeviceState dev, string time, string life)> Snapshot()
        {
            var all = new List<DeviceState>(_ghub.Snapshot());
            lock (_gate)
            {
                all.AddRange(_hsc);
                foreach (var b in _bt)
                    if (!all.Any(a => a.Name != null && (a.Name.Contains(b.Name, StringComparison.OrdinalIgnoreCase)
                                                         || b.Name.Contains(a.Name, StringComparison.OrdinalIgnoreCase))))
                        all.Add(b);
            }
            return all.OrderBy(d => KindOrder(d.Kind)).ThenBy(d => d.Name)
                      .Select(d => { var (t, l) = _est.Estimate(d); return (d, t, l); }).ToList();
        }

        static int KindOrder(string k) => k switch { "mouse" => 0, "keyboard" => 1, "headset" => 2, "controller" => 3, _ => 4 };

        public string GHubStatus => _ghub.Status;

        public void Dispose()
        {
            _run = false;
            _wake.Set();
            _ghub.Dispose();
        }
    }
}
