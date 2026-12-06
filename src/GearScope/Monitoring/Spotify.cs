using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GearScope.Monitoring
{
    /// <summary>
    /// Spotify "Liked Songs" for the player heart (port of the Rainmeter Media-Collector):
    ///  - the whole Liked Songs list is kept on this PC (spotify_liked.tsv) and the heart is
    ///    decided locally (title / artist / length): changing tracks costs no request;
    ///  - sync only while Spotify plays: whole list once a day (1 request / 2 s),
    ///    first page when you leave the Spotify window or hover the heart (at most once a
    ///    minute) and every 10 min; a different total reloads the list (at most every 15 min);
    ///  - HTTP 429 pauses all calls for as long as Spotify asks, saved across restarts.
    /// Files use the same format as the skin, so an existing skin setup is imported.
    /// </summary>
    public sealed class SpotifyService
    {
        public const int Port = 8957;
        public const string Redirect = "http://127.0.0.1:8957/callback";
        const string Scopes = "user-library-read user-library-modify user-read-currently-playing";

        class Entry { public string TK; public string[] AK; public double D; }

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        readonly object _gate = new object();
        string AuthFile => Path.Combine(Paths.DataDir, "spotify.dat");
        string StateFile => Path.Combine(Paths.DataDir, "spotify_state.json");
        string LibFile => Path.Combine(Paths.DataDir, "spotify_liked.tsv");
        static string SkinData => Path.Combine(Skins.SkinDir, "@Resources", "Data");

        string _clientId, _refresh, _access;
        DateTime _expires = DateTime.MinValue;
        public DateTime BackoffUntil { get; private set; } = DateTime.MinValue;
        Dictionary<string, string> _uris = new Dictionary<string, string>();
        Dictionary<string, Entry> _lib = new Dictionary<string, Entry>();
        DateTime _fullSync = DateTime.MinValue, _lastCheck = DateTime.MinValue, _nextCall = DateTime.MinValue, _lastFullStart = DateTime.MinValue;
        bool _ready;
        int _fullOffset = -1;
        Dictionary<string, Entry> _fullBuffer;
        volatile bool _checkWanted;
        public int LibVersion { get; private set; }
        public string Status { get; private set; } = "";
        /// <summary>Set by the engine: Spotify is the current media source (sync only then).</summary>
        public volatile bool Active;
        Thread _thread;

        public bool Connected => _refresh != null;
        public bool Blocked => DateTime.Now < BackoffUntil;

        public void Start()
        {
            ImportFromSkin();
            LoadAuth();
            LoadState();
            LoadLib();
            UpdateStatus();
            _thread = new Thread(Loop) { IsBackground = true, Name = "spotify", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        // ------------------------------------------------------------------ files
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DATA_BLOB { public int cbData; public IntPtr pbData; }
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptProtectData(ref DATA_BLOB i, string desc, IntPtr e, IntPtr r, IntPtr p, int f, ref DATA_BLOB o);
        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CryptUnprotectData(ref DATA_BLOB i, IntPtr desc, IntPtr e, IntPtr r, IntPtr p, int f, ref DATA_BLOB o);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

        static byte[] Dpapi(byte[] data, bool protect)
        {
            var input = new DATA_BLOB { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
            var output = new DATA_BLOB();
            try
            {
                Marshal.Copy(data, 0, input.pbData, data.Length);
                bool ok = protect ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref output)
                                  : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, ref output);
                if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
                var r = new byte[output.cbData];
                Marshal.Copy(output.pbData, r, 0, output.cbData);
                return r;
            }
            finally
            {
                Marshal.FreeHGlobal(input.pbData);
                if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
            }
        }

        /// <summary>Same format as PowerShell ConvertFrom-SecureString: hex of DPAPI(UTF-16 JSON).</summary>
        static void WriteAuthFile(string path, string clientId, string refresh)
        {
            string json = JsonSerializer.Serialize(new Dictionary<string, string> { ["client_id"] = clientId, ["refresh_token"] = refresh });
            var enc = Dpapi(Encoding.Unicode.GetBytes(json), true);
            File.WriteAllText(path + ".tmp", Convert.ToHexString(enc).ToLowerInvariant(), Encoding.ASCII);
            File.Move(path + ".tmp", path, true);
        }

        static (string id, string refresh) ReadAuthFile(string path)
        {
            var bytes = Convert.FromHexString(File.ReadAllText(path).Trim());
            using var doc = JsonDocument.Parse(Encoding.Unicode.GetString(Dpapi(bytes, false)));
            return (doc.RootElement.GetProperty("client_id").GetString(), doc.RootElement.GetProperty("refresh_token").GetString());
        }

        void ImportFromSkin()
        {
            try
            {
                if (File.Exists(AuthFile) || !Directory.Exists(SkinData)) return;
                string a = Path.Combine(SkinData, "spotify.dat");
                if (!File.Exists(a)) return;
                ReadAuthFile(a);   // readable by this user?
                File.Copy(a, AuthFile, true);
                foreach (var f in new[] { "spotify_state.json", "spotify_liked.tsv" })
                    if (File.Exists(Path.Combine(SkinData, f))) File.Copy(Path.Combine(SkinData, f), Path.Combine(Paths.DataDir, f), true);
                Log.Write("Spotify: imported the Rainmeter skin setup");
            }
            catch (Exception ex) { Log.Error("spotify import", ex); }
        }

        void LoadAuth()
        {
            try
            {
                if (!File.Exists(AuthFile)) return;
                (_clientId, _refresh) = ReadAuthFile(AuthFile);
            }
            catch (Exception ex) { Log.Error("spotify auth", ex); _refresh = null; }
        }

        void SaveRefresh()
        {
            try
            {
                WriteAuthFile(AuthFile, _clientId, _refresh);
                // keep the Rainmeter skin working too (Spotify can replace the refresh token)
                string skin = Path.Combine(SkinData, "spotify.dat");
                if (File.Exists(skin)) WriteAuthFile(skin, _clientId, _refresh);
            }
            catch (Exception ex) { Log.Error("spotify save", ex); }
        }

        void LoadState()
        {
            try
            {
                if (!File.Exists(StateFile)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(StateFile));
                var r = doc.RootElement;
                if (r.TryGetProperty("BackoffUntil", out var b) && DateTime.TryParse(b.GetString(), null, DateTimeStyles.RoundtripKind, out var t))
                    BackoffUntil = t.Kind == DateTimeKind.Utc ? t.ToLocalTime() : t;
                if (r.TryGetProperty("Uris", out var u) && u.ValueKind == JsonValueKind.Object)
                    foreach (var p in u.EnumerateObject()) _uris[p.Name] = p.Value.GetString();
            }
            catch { }
        }

        void SaveState()
        {
            try
            {
                if (_uris.Count > 500) _uris.Clear();
                var o = new Dictionary<string, object> { ["BackoffUntil"] = BackoffUntil.ToString("o"), ["Uris"] = _uris };
                File.WriteAllText(StateFile, JsonSerializer.Serialize(o));
            }
            catch { }
        }

        void LoadLib()
        {
            try
            {
                if (!File.Exists(LibFile)) return;
                var items = new Dictionary<string, Entry>();
                foreach (var line in File.ReadAllLines(LibFile, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p[0] == "#meta" && p.Length >= 3)
                    {
                        _fullSync = DateTime.Parse(p[1], null, DateTimeStyles.RoundtripKind);
                        _lastCheck = DateTime.Parse(p[2], null, DateTimeStyles.RoundtripKind);
                        _ready = true;
                    }
                    else if (p.Length >= 4)
                        items[p[0]] = new Entry { TK = p[1], AK = p[2].Split(' ', StringSplitOptions.RemoveEmptyEntries), D = double.Parse(p[3], CultureInfo.InvariantCulture) };
                }
                lock (_gate) { _lib = items; LibVersion++; }
            }
            catch { _lib = new Dictionary<string, Entry>(); _ready = false; }
        }

        void SaveLib()
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("#meta\t").Append(_fullSync.ToString("o")).Append('\t').Append(_lastCheck.ToString("o")).Append('\n');
                lock (_gate)
                    foreach (var kv in _lib)
                        sb.Append(kv.Key).Append('\t').Append(kv.Value.TK).Append('\t').Append(string.Join(" ", kv.Value.AK)).Append('\t')
                          .Append(kv.Value.D.ToString(CultureInfo.InvariantCulture)).Append('\n');
                File.WriteAllText(LibFile, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        // ------------------------------------------------------------------ matching
        public static string Key(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder();
            foreach (char ch in text.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        static Entry NewEntry(string title, IEnumerable<string> artists, double len) =>
            new Entry { TK = Key(title), AK = artists.Select(Key).Where(k => k != "").ToArray(), D = len };

        static bool SameTrack(Entry e, string win, string wa, double len)
        {
            bool nameOk = e.TK != "" && (e.TK == win || e.TK.StartsWith(win) || win.StartsWith(e.TK));
            bool lenOk = len > 0 && e.D > 0 && Math.Abs(e.D - len) <= 2;
            if (!nameOk && !lenOk) return false;
            bool artistOk = wa != "" && e.AK.Any(k => wa.Contains(k) || k.Contains(wa));
            return (nameOk && (artistOk || lenOk)) || (artistOk && lenOk);
        }

        string FindLiked(string title, string artist, double len)
        {
            string win = Key(title), wa = Key(artist);
            if (win == "") return null;
            lock (_gate)
                foreach (var kv in _lib)
                    if (SameTrack(kv.Value, win, wa, len)) return kv.Key;
            return null;
        }

        string _cacheKey;
        int _cacheVersion = -1, _cacheState;
        readonly Dictionary<string, int> _override = new Dictionary<string, int>();

        /// <summary>1 liked, 0 not liked, -1 not connected, -2 limit reached and unknown.</summary>
        public int LikedState(string title, string artist, double len)
        {
            if (!Connected) return -1;
            string k = Key(title) + "|" + Key(artist);
            lock (_override) if (_override.TryGetValue(k, out var o)) return o;
            if (k != _cacheKey || _cacheVersion != LibVersion)
            {
                _cacheKey = k;
                _cacheVersion = LibVersion;
                _cacheState = FindLiked(title, artist, len) != null ? 1 : 0;
            }
            if (_cacheState == 0 && !_ready && Blocked) return -2;
            return _cacheState;
        }

        /// <summary>The user hovers the heart: check the newest likes soon.</summary>
        public void Peek() => _checkWanted = true;

        // ------------------------------------------------------------------ API
        void UpdateStatus()
        {
            if (!Connected) Status = Loc.T("Sp.NotConnected");
            else if (Blocked) Status = Loc.F("Sp.Paused", BackoffUntil.ToString("dd/MM HH:mm"));
            else if (_fullOffset >= 0) Status = Loc.F("Sp.Syncing", _fullBuffer?.Count ?? 0);
            else if (_ready) Status = Loc.F("Sp.Synced", _lib.Count);
            else Status = Loc.T("Sp.Ok");
        }

        async Task<string> Token()
        {
            if (_refresh == null) return null;
            if (_access != null && DateTime.UtcNow < _expires) return _access;
            try
            {
                var body = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["refresh_token"] = _refresh, ["client_id"] = _clientId
                });
                using var r = await Http.PostAsync("https://accounts.spotify.com/api/token", body);
                string text = await r.Content.ReadAsStringAsync();
                if (r.StatusCode == HttpStatusCode.BadRequest || r.StatusCode == HttpStatusCode.Unauthorized)
                {
                    Status = Loc.T("Sp.Expired");
                    _refresh = null;
                    return null;
                }
                if (!r.IsSuccessStatusCode) { BackoffUntil = DateTime.Now.AddSeconds(60); return null; }
                using var doc = JsonDocument.Parse(text);
                _access = doc.RootElement.GetProperty("access_token").GetString();
                _expires = DateTime.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32() - 60);
                if (doc.RootElement.TryGetProperty("refresh_token", out var rt) && rt.GetString() is string nr && nr != _refresh)
                {
                    _refresh = nr;
                    SaveRefresh();
                }
                return _access;
            }
            catch (Exception ex) { Log.Error("spotify token", ex); BackoffUntil = DateTime.Now.AddSeconds(60); return null; }
        }

        /// <summary>Returns the JSON text, or null on failure (429 / 403 set the pause).</summary>
        async Task<(bool ok, string json)> Call(HttpMethod method, string url)
        {
            if (Blocked) return (false, null);
            string tok = await Token();
            if (tok == null) return (false, null);
            try
            {
                using var req = new HttpRequestMessage(method, url);
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tok);
                if (method != HttpMethod.Get) req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                using var r = await Http.SendAsync(req);
                string text = await r.Content.ReadAsStringAsync();
                if (r.IsSuccessStatusCode) return (true, text);
                switch ((int)r.StatusCode)
                {
                    case 401: _access = null; break;
                    case 403:
                        Status = Loc.T("Sp.Forbidden");
                        BackoffUntil = DateTime.Now.AddMinutes(5);
                        SaveState();
                        break;
                    case 429:
                        double wait = r.Headers.RetryAfter?.Delta?.TotalSeconds ?? 120;
                        BackoffUntil = DateTime.Now.AddSeconds(Math.Max(30, wait));
                        Log.Write("Spotify 429, paused until " + BackoffUntil);
                        SaveState();
                        break;
                }
                return (false, null);
            }
            catch (Exception ex) { Log.Error("spotify call", ex); return (false, null); }
        }

        static IEnumerable<(string uri, Entry e)> ParseTracks(JsonElement root)
        {
            if (!root.TryGetProperty("items", out var items)) yield break;
            foreach (var it in items.EnumerateArray())
            {
                if (!it.TryGetProperty("track", out var t) || t.ValueKind != JsonValueKind.Object) continue;
                string uri = t.TryGetProperty("uri", out var u) ? u.GetString() : null;
                if (string.IsNullOrEmpty(uri)) continue;
                var artists = t.TryGetProperty("artists", out var a) ? a.EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList() : new List<string>();
                yield return (uri, NewEntry(t.GetProperty("name").GetString(), artists, t.GetProperty("duration_ms").GetDouble() / 1000));
            }
        }

        // ------------------------------------------------------------------ sync loop
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        uint _fgPid;
        bool _fgIsSpotify, _fgWasSpotify;

        void WatchFocus()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            if (pid != 0 && pid != _fgPid)
            {
                _fgPid = pid;
                try { using var p = Process.GetProcessById((int)pid); _fgIsSpotify = p.ProcessName == "Spotify"; } catch { _fgIsSpotify = false; }
            }
            if (_fgWasSpotify && !_fgIsSpotify) _checkWanted = true;
            _fgWasSpotify = _fgIsSpotify;
        }

        void Loop()
        {
            while (true)
            {
                try
                {
                    if (Connected && Active)
                    {
                        WatchFocus();
                        StepSync().GetAwaiter().GetResult();
                    }
                    UpdateStatus();
                }
                catch (Exception ex) { Log.Error("spotify loop", ex); }
                Thread.Sleep(1000);
            }
        }

        async Task StepSync()
        {
            if (DateTime.Now < _nextCall || Blocked) return;
            const string Base = "https://api.spotify.com/v1/me/tracks?market=from_token&limit=50&offset=";
            if (_fullOffset >= 0)
            {
                _nextCall = DateTime.Now.AddSeconds(2);
                var (ok, json) = await Call(HttpMethod.Get, Base + _fullOffset);
                if (!ok) { _nextCall = DateTime.Now.AddMinutes(2); return; }
                using var doc = JsonDocument.Parse(json);
                foreach (var (uri, e) in ParseTracks(doc.RootElement)) _fullBuffer[uri] = e;
                _fullOffset += 50;
                if (!doc.RootElement.TryGetProperty("next", out var next) || next.ValueKind == JsonValueKind.Null)
                {
                    lock (_gate) { _lib = _fullBuffer; LibVersion++; }
                    _fullSync = _lastCheck = DateTime.Now;
                    _ready = true;
                    _fullOffset = -1;
                    _fullBuffer = null;
                    SaveLib();
                    Log.Write("Spotify: liked songs synced: " + _lib.Count);
                }
                return;
            }
            if (!_ready || (DateTime.Now - _fullSync).TotalHours >= 24)
            {
                _fullOffset = 0;
                _fullBuffer = new Dictionary<string, Entry>();
                _lastFullStart = DateTime.Now;
                return;
            }
            double since = (DateTime.Now - _lastCheck).TotalSeconds;
            if ((_checkWanted && since >= 60) || since >= 600)
            {
                _checkWanted = false;
                _nextCall = DateTime.Now.AddSeconds(2);
                var (ok, json) = await Call(HttpMethod.Get, Base + "0");
                if (!ok) { _nextCall = DateTime.Now.AddMinutes(5); return; }
                using var doc = JsonDocument.Parse(json);
                int added = 0;
                lock (_gate)
                    foreach (var (uri, e) in ParseTracks(doc.RootElement))
                        if (!_lib.ContainsKey(uri)) { _lib[uri] = e; added++; }
                _lastCheck = DateTime.Now;
                int total = doc.RootElement.TryGetProperty("total", out var tt) ? tt.GetInt32() : _lib.Count;
                if (total != _lib.Count && (DateTime.Now - _lastFullStart).TotalMinutes >= 15)
                {
                    _fullOffset = 0;
                    _fullBuffer = new Dictionary<string, Entry>();
                    _lastFullStart = DateTime.Now;
                }
                if (added > 0) LibVersion++;
                SaveLib();
            }
        }

        // ------------------------------------------------------------------ heart click
        async Task<string> ResolveUri(string title, string artist, double len)
        {
            string ck = Key(title) + "|" + Key(artist);
            string liked = FindLiked(title, artist, len);
            if (liked != null) return liked;
            if (_uris.TryGetValue(ck, out var cached)) return cached;
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) await Task.Delay(700);   // the API can lag right after a track change
                var (ok, json) = await Call(HttpMethod.Get, "https://api.spotify.com/v1/me/player/currently-playing?additional_types=track,episode");
                if (!ok || string.IsNullOrEmpty(json)) continue;
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) continue;
                var artists = item.TryGetProperty("artists", out var a) ? a.EnumerateArray().Select(x => x.GetProperty("name").GetString()) : Enumerable.Empty<string>();
                var e = NewEntry(item.GetProperty("name").GetString(), artists, item.GetProperty("duration_ms").GetDouble() / 1000);
                if (SameTrack(e, Key(title), Key(artist), len))
                {
                    string uri = item.GetProperty("uri").GetString();
                    _uris[ck] = uri;
                    SaveState();
                    return uri;
                }
            }
            return null;
        }

        /// <summary>Like / unlike the track shown. The heart changes at once and goes back on failure.</summary>
        public async Task Toggle(string title, string artist, double len)
        {
            if (!Connected || Blocked) return;
            string k = Key(title) + "|" + Key(artist);
            int was = LikedState(title, artist, len);
            bool like = was != 1;
            lock (_override) _override[k] = like ? 1 : 0;
            try
            {
                string uri = await ResolveUri(title, artist, len);
                if (uri == null) return;
                var (ok, _) = await Call(like ? HttpMethod.Put : HttpMethod.Delete,
                    "https://api.spotify.com/v1/me/library?uris=" + Uri.EscapeDataString(uri));
                if (!ok) return;
                lock (_gate)
                {
                    if (like) _lib[uri] = NewEntry(title, new[] { artist }, len);
                    else _lib.Remove(uri);
                    LibVersion++;
                }
                if (_ready) SaveLib();
            }
            finally { lock (_override) _override.Remove(k); }
        }

        // ------------------------------------------------------------------ connect (PKCE)
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>Opens the Spotify consent page and waits for the redirect on 127.0.0.1:8957.</summary>
        public async Task<string> Connect(string clientId, Action<string> report)
        {
            clientId = (clientId ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(clientId, "^[0-9a-fA-F]{32}$")) return Loc.T("Sp.BadId");
            string verifier = B64(RandomNumberGenerator.GetBytes(48));
            string challenge = B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            string state = B64(RandomNumberGenerator.GetBytes(16));
            string url = "https://accounts.spotify.com/authorize?response_type=code&client_id=" + clientId +
                         "&scope=" + Uri.EscapeDataString(Scopes) + "&redirect_uri=" + Uri.EscapeDataString(Redirect) +
                         "&state=" + state + "&code_challenge_method=S256&code_challenge=" + challenge;
            var listener = new TcpListener(IPAddress.Loopback, Port);
            try { listener.Start(); } catch { return Loc.T("Sp.Port"); }
            string query = null;
            try
            {
                Elevation.OpenUrl(url);
                report(Loc.T("Sp.Waiting"));
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                while (query == null)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(cts.Token); }
                    catch (OperationCanceledException) { return Loc.T("Sp.Timeout"); }
                    using (client)
                    {
                        var stream = client.GetStream();
                        var reader = new StreamReader(stream);
                        string first = await reader.ReadLineAsync() ?? "";
                        var m = System.Text.RegularExpressions.Regex.Match(first, @"^GET /callback\?(\S*) HTTP");
                        string body = m.Success
                            ? "<html><body style=\"font-family:Segoe UI;background:#0D0F14;color:#F2F4F8;padding:40px\"><h2>GearScope</h2><p>OK. You can close this tab.</p></body></html>"
                            : "";
                        if (m.Success) query = m.Groups[1].Value;
                        var bytes = Encoding.UTF8.GetBytes(body);
                        var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(head);
                        await stream.WriteAsync(bytes);
                    }
                }
            }
            finally { listener.Stop(); }

            var p = query.Split('&').Select(x => x.Split('=', 2)).Where(x => x.Length == 2)
                         .ToDictionary(x => x[0], x => Uri.UnescapeDataString(x[1]));
            if (p.TryGetValue("error", out var err)) return Loc.F("Sp.Refused", err);
            if (!p.TryGetValue("state", out var st) || st != state || !p.TryGetValue("code", out var code)) return Loc.F("Sp.Refused", "state");
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect,
                ["client_id"] = clientId, ["code_verifier"] = verifier
            });
            using var r = await Http.PostAsync("https://accounts.spotify.com/api/token", form);
            string text = await r.Content.ReadAsStringAsync();
            if (!r.IsSuccessStatusCode) return Loc.F("Sp.Refused", (int)r.StatusCode + " " + text);
            using var doc = JsonDocument.Parse(text);
            _clientId = clientId;
            _refresh = doc.RootElement.GetProperty("refresh_token").GetString();
            _access = doc.RootElement.GetProperty("access_token").GetString();
            _expires = DateTime.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32() - 60);
            SaveRefresh();
            UpdateStatus();
            return null;
        }

        public void Disconnect()
        {
            _refresh = null;
            _access = null;
            try { File.Delete(AuthFile); } catch { }
            UpdateStatus();
        }
    }
}
