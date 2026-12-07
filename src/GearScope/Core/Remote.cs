using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using GearScope.Monitoring;

namespace GearScope
{
    /// <summary>
    /// The phone page of GearScope, reached only through HubStation, as the phone pages of ClipShelf and
    /// FileDeck: a small HTTP server on 127.0.0.1 (never the network), and a "link" file in HubStation's
    /// data (%APPDATA%\HubStation\links\gearscope.json: port, key, process) that HubStation reads to relay
    /// the phone's requests to it, each with the key of this run in "x-hub-key". A request without it is
    /// refused, so no other program of the PC reads it either.
    ///
    /// The page only shows: CPU, graphics, memory, network, drives, wireless devices, what plays. While a
    /// phone asks for the state, the engine reads as for the dashboard (Engine.PhoneWatching).
    ///
    /// A plain TcpListener rather than HttpListener: HttpListener needs a URL reservation when GearScope
    /// runs without administrator rights. The answers are written by hand (Utf8JsonWriter), with no
    /// reflection, so the trimmed build keeps working.
    /// </summary>
    public sealed class Remote : IDisposable
    {
        public const int DefaultPort = 47813;
        const string LinkId = "gearscope";
        const int MaxHead = 16 * 1024;
        // A phone polls the state every 2 s; after this long without a request it no longer watches.
        static readonly TimeSpan WatchFor = TimeSpan.FromSeconds(8);

        readonly MainVM _vm;
        readonly Engine _engine;
        readonly Dispatcher _ui;
        readonly string _key = Base64Url(RandomNumberGenerator.GetBytes(32));
        TcpListener _listener;
        CancellationTokenSource _stop;
        Timer _watch;
        string _linkFile;
        long _lastAsk;
        // Any request of the phone page: a GearScope started by HubStation for it (--hub-serve) quits
        // once none came for a while.
        long _lastRequest = DateTime.UtcNow.Ticks;

        /// <summary>Started for a phone without a window: the link says so, and HubStation shows it as in the background.</summary>
        public Func<bool> Background { get; set; } = () => false;

        /// <summary>How long no phone page has asked anything.</summary>
        public TimeSpan IdleFor => TimeSpan.FromTicks(DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastRequest));

        /// <summary>Writes the link again, after the window opened: no longer in the background.</summary>
        public void Relink() { if (_listener != null) WriteLink(); }

        public int Port { get; private set; }
        public string Key => _key;
        /// <summary>The link was written: HubStation can relay to this page.</summary>
        public bool Linked => _linkFile != null;

        public Remote(MainVM vm, Engine engine, Dispatcher ui) { _vm = vm; _engine = engine; _ui = ui; }

        static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>Where HubStation looks for the links: its data folder, only if HubStation is there.</summary>
        static string LinksDir()
        {
            string forced = Environment.GetEnvironmentVariable("HUBSTATION_LINKS");
            if (!string.IsNullOrEmpty(forced)) return forced;
            string hub = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HubStation");
            return Directory.Exists(hub) ? Path.Combine(hub, "links") : null;
        }

        /// <summary>Opens the server (its own port, or any free one) and writes the link. Never throws.</summary>
        public void Start()
        {
            try
            {
                foreach (int port in new[] { DefaultPort, 0 })
                {
                    try
                    {
                        var listener = new TcpListener(IPAddress.Loopback, port);
                        listener.Start();
                        _listener = listener;
                        break;
                    }
                    catch (SocketException) { }
                }
                if (_listener == null) return;
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _stop = new CancellationTokenSource();
                // On the thread pool: started from the UI thread, the loop would come back to it after
                // each connection, and wait for it whenever it is busy.
                var stop = _stop.Token;
                _ = Task.Run(() => AcceptLoop(stop));
                _watch = new Timer(_ => CheckWatching(), null, 2000, 2000);
                WriteLink();
                Log.Write("phone page on 127.0.0.1:" + Port + (Linked ? ", linked to HubStation" : ", HubStation not found"));
            }
            catch (Exception ex) { Log.Write("phone page failed: " + ex.Message); }
        }

        void WriteLink()
        {
            string dir = LinksDir();
            if (dir == null) return;
            try
            {
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, LinkId + ".json");
                using (var stream = new MemoryStream())
                {
                    using (var w = new Utf8JsonWriter(stream))
                    {
                        w.WriteStartObject();
                        w.WriteString("id", LinkId);
                        w.WriteString("name", "GearScope");
                        w.WriteString("version", Updater.Current.ToString());
                        w.WriteNumber("port", Port);
                        w.WriteString("key", _key);
                        w.WriteNumber("pid", Environment.ProcessId);
                        w.WriteString("exe", Paths.Exe);
                        bool background = false;
                        try { background = Background(); } catch { }
                        w.WriteBoolean("background", background);
                        w.WriteEndObject();
                    }
                    // Written aside, then put in place: HubStation never reads half a file.
                    File.WriteAllBytes(file + ".tmp", stream.ToArray());
                    File.Move(file + ".tmp", file, true);
                }
                _linkFile = file;
            }
            catch (Exception ex) { Log.Write("phone link not written: " + ex.Message); }
        }

        /// <summary>The phone stopped asking: the engine goes back to what the screen needs.</summary>
        void CheckWatching()
        {
            bool watching = DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastAsk) < WatchFor.Ticks;
            if (_engine != null && _engine.PhoneWatching != watching) _engine.PhoneWatching = watching;
        }

        async Task AcceptLoop(CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(stop); }
                catch { return; }
                _ = Task.Run(() => Serve(client));
            }
        }

        async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;
                    var stream = client.GetStream();
                    var request = await ReadHead(stream);
                    if (request == null) return;
                    Interlocked.Exchange(ref _lastRequest, DateTime.UtcNow.Ticks);
                    var (status, type, body, cache) = await Answer(request);
                    await Send(stream, status, type, body, cache, request.Method == "HEAD");
                }
                catch { }
            }
        }

        sealed class Request
        {
            public string Method, Path;
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The request line and headers. Bodies are never read: the page only reads.</summary>
        static async Task<Request> ReadHead(NetworkStream stream)
        {
            var buffer = new byte[MaxHead];
            int length = 0;
            while (length < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(length, buffer.Length - length));
                if (read <= 0) return null;
                length += read;
                string text = Encoding.ASCII.GetString(buffer, 0, length);
                int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0) continue;
                var lines = text.Substring(0, end).Split("\r\n");
                var first = lines[0].Split(' ');
                if (first.Length < 3) return null;
                var request = new Request { Method = first[0], Path = first[1] };
                foreach (var line in lines.Skip(1))
                {
                    int colon = line.IndexOf(':');
                    if (colon > 0) request.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                }
                return request;
            }
            return null;
        }

        static readonly Dictionary<string, (string Resource, string Type)> Files = new Dictionary<string, (string, string)>
        {
            ["/"] = ("index.html", "text/html; charset=utf-8"),
            ["/app.js"] = ("app.js", "text/javascript; charset=utf-8"),
            ["/app.css"] = ("app.css", "text/css; charset=utf-8"),
            ["/icon.png"] = ("icon.png", "image/png"),
        };

        async Task<(int, string, byte[], bool)> Answer(Request request)
        {
            if (!request.Headers.TryGetValue("x-hub-key", out var key) || !SameKey(key))
                return (403, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("HubStation only"), false);
            if (request.Method != "GET" && request.Method != "HEAD")
                return (405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("read only"), false);
            string path = request.Path.Split('?')[0];
            if (Files.TryGetValue(path, out var file))
            {
                var bytes = Embedded(file.Resource);
                return bytes == null ? (404, "text/plain", Array.Empty<byte>(), false) : (200, file.Type, bytes, true);
            }
            if (path == "/api/hello") return (200, "application/json; charset=utf-8", await OnUi(Hello), false);
            if (path == "/api/state")
            {
                bool was = _engine?.PhoneWatching == true;
                Interlocked.Exchange(ref _lastAsk, DateTime.UtcNow.Ticks);
                if (!was && _engine != null) { _engine.PhoneWatching = true; _engine.Wake(); }
                return (200, "application/json; charset=utf-8", await OnUi(State), false);
            }
            return (404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("not found"), false);
        }

        bool SameKey(string given)
        {
            var a = Encoding.ASCII.GetBytes(given ?? "");
            var b = Encoding.ASCII.GetBytes(_key);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }

        /// <summary>The view models belong to the UI thread: the answer is written there.</summary>
        async Task<byte[]> OnUi(Action<Utf8JsonWriter> write)
        {
            return await _ui.InvokeAsync(() =>
            {
                using var stream = new MemoryStream();
                using (var w = new Utf8JsonWriter(stream)) write(w);
                return stream.ToArray();
            }, DispatcherPriority.Background).Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        static byte[] Embedded(string name)
        {
            using var stream = typeof(Remote).Assembly.GetManifestResourceStream("Phone/" + name);
            if (stream == null) return null;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }

        // The texts the page shows: its own (Ph.*) and the names of the dashboard's blocks and labels.
        static readonly string[] TextKeys = { "Ph.", "Name.", "Lbl.", "Txt.NoDevices" };

        void Hello(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteString("language", Loc.Current);
            w.WriteString("version", Updater.Current.ToString());
            w.WriteBoolean("light", Theme.IsLight);
            w.WriteStartObject("colors");
            foreach (var kv in Theme.CurrentPalette()) w.WriteString(kv.Key, "#" + kv.Value);
            w.WriteEndObject();
            w.WriteStartObject("texts");
            foreach (var key in Loc.Keys.Where(k => TextKeys.Any(prefix => k.StartsWith(prefix, StringComparison.Ordinal)))) w.WriteString(key, Loc.T(key));
            w.WriteEndObject();
            w.WriteEndObject();
        }

        static void Text(Utf8JsonWriter w, string name, string value) => w.WriteString(name, value ?? "");
        static void Number(Utf8JsonWriter w, string name, double value) => w.WriteNumber(name, double.IsFinite(value) ? Math.Round(value, 1) : 0);

        /// <summary>The last minute of a graph, as the dashboard draws it.</summary>
        static void Graph(Utf8JsonWriter w, string name, double[] values)
        {
            w.WriteStartArray(name);
            foreach (var v in values ?? Array.Empty<double>()) w.WriteNumberValue(double.IsFinite(v) ? Math.Round(v, 1) : 0);
            w.WriteEndArray();
        }

        void State(Utf8JsonWriter w)
        {
            var vm = _vm;
            w.WriteStartObject();
            w.WriteBoolean("gaming", _engine?.FullScreen == true && Settings.Current.GameMode);
            w.WriteBoolean("admin", vm.IsAdmin);

            w.WriteStartObject("cpu");
            w.WriteBoolean("ready", vm.Ready.cpu);
            Text(w, "name", vm.Cpu.Name); Number(w, "load", vm.Cpu.Load); Text(w, "loadText", vm.Cpu.LoadText);
            Text(w, "temp", vm.Cpu.Temp); Text(w, "clock", vm.Cpu.Clock); Text(w, "power", vm.Cpu.Power);
            Graph(w, "history", vm.Cpu.History);
            w.WriteEndObject();

            w.WriteStartObject("gpu");
            w.WriteBoolean("ready", vm.Ready.gpu);
            Text(w, "name", vm.Gpu.Name); Number(w, "load", vm.Gpu.Load); Text(w, "loadText", vm.Gpu.LoadText);
            Text(w, "temp", vm.Gpu.Temp); Text(w, "hotSpot", vm.Gpu.HotSpot); Text(w, "vram", vm.Gpu.Vram);
            Number(w, "vramPct", vm.Gpu.VramPct); Text(w, "clock", vm.Gpu.Clock); Text(w, "power", vm.Gpu.Power); Text(w, "fan", vm.Gpu.Fan);
            Graph(w, "history", vm.Gpu.History);
            w.WriteEndObject();

            w.WriteStartObject("ram");
            w.WriteBoolean("ready", vm.Ram.TotalBytes > 0);
            Number(w, "pct", vm.Ram.Pct); Text(w, "pctText", vm.Ram.PctText); Text(w, "used", vm.Ram.Used);
            Text(w, "total", vm.Ram.Total); Text(w, "available", vm.Ram.Available); Text(w, "modules", vm.Ram.ModulesName);
            Graph(w, "history", vm.Ram.History);
            w.WriteEndObject();

            w.WriteStartObject("net");
            w.WriteBoolean("ready", vm.Ready.net);
            Text(w, "down", vm.Net.Down); Text(w, "up", vm.Net.Up); Text(w, "adapter", vm.Net.Adapter); Text(w, "ping", vm.Net.Ping);
            Graph(w, "historyDown", vm.Net.HistDown); Graph(w, "historyUp", vm.Net.HistUp);
            w.WriteEndObject();

            w.WriteStartArray("drives");
            foreach (var d in vm.Drives)
            {
                w.WriteStartObject();
                Text(w, "title", d.Title); Text(w, "free", d.Free); Number(w, "pct", d.Pct);
                w.WriteString("level", d.Pct >= 95 ? "low" : d.Pct >= 90 ? "warn" : "ok");
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("devices");
            foreach (var d in vm.Devices)
            {
                w.WriteStartObject();
                Text(w, "name", d.Name); Text(w, "source", d.Source); Text(w, "status", d.Status); Text(w, "time", d.Time);
                Text(w, "pctText", d.PctText); Number(w, "pct", d.Pct); w.WriteBoolean("charging", d.Charging); w.WriteBoolean("online", d.Online);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteBoolean("devicesReady", vm.Ready.devices);

            w.WriteStartObject("media");
            w.WriteBoolean("has", vm.Media.HasSession); w.WriteBoolean("playing", vm.Media.Playing);
            Text(w, "title", vm.Media.Title); Text(w, "artist", vm.Media.Artist); Text(w, "source", vm.Media.SourceName);
            Text(w, "pos", vm.Media.Pos); Text(w, "len", vm.Media.Len); Number(w, "pct", vm.Media.Pct);
            w.WriteEndObject();

            w.WriteStartObject("system");
            Text(w, "os", vm.Sys.Os); Text(w, "uptime", vm.Sys.Uptime); Text(w, "board", vm.Sys.Board);
            Text(w, "machine", Environment.MachineName);
            w.WriteEndObject();
            w.WriteEndObject();
        }

        static async Task Send(NetworkStream stream, int status, string type, byte[] body, bool cache, bool headOnly)
        {
            string reason = status switch { 200 => "OK", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", _ => "Error" };
            var head = new StringBuilder()
                .Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n")
                .Append("Content-Type: ").Append(type).Append("\r\n")
                .Append("Content-Length: ").Append(body.Length).Append("\r\n")
                .Append("Cache-Control: ").Append(cache ? "no-cache" : "no-store").Append("\r\n")
                .Append("X-Content-Type-Options: nosniff\r\n")
                .Append("Content-Security-Policy: default-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'\r\n")
                .Append("Connection: close\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()));
            if (!headOnly) await stream.WriteAsync(body);
        }

        public void Dispose()
        {
            try { _stop?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            try { _watch?.Dispose(); } catch { }
            // Only our own link: a newer GearScope may have written its own since.
            try
            {
                if (_linkFile != null && File.Exists(_linkFile) && File.ReadAllText(_linkFile).Contains(_key)) File.Delete(_linkFile);
            }
            catch { }
            if (_engine != null) _engine.PhoneWatching = false;
        }
    }
}
