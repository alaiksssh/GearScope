using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace GearScope
{
    /// <summary>
    /// Updates of GearScope from the releases of the public GitHub repository alaiksssh/GearScope, as
    /// ClipShelf does: the app looks 20 s after its start and every hour, and offers a newer version.
    /// Nothing is downloaded before the user asks for it. The installer is checked against the sha256
    /// published next to it, read back from the disk (this PC flips bits in RAM), then it runs with
    /// "Installer et redémarrer", or when the app is quit from its icon. The app normally runs elevated
    /// (scheduled task), so the installer starts without a UAC prompt; otherwise Windows asks.
    /// Only the installed app looks (Program Files), never a check or a build run from elsewhere,
    /// and GEARSCOPE_UPDATES=off turns it off.
    /// </summary>
    public static class Updater
    {
        public const string Owner = "alaiksssh", Repo = "GearScope";
        static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(20), Every = TimeSpan.FromHours(1);

        /// <summary>The version running, as three numbers (the build number of .NET is left out).</summary>
        public static Version Current { get; } = Short(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

        public enum Stage { None, Offered, Downloading, Ready, Failed }

        public sealed class Release
        {
            public Version Version;
            public string Notes = "";
            public string Installer;      // file name of the installer asset
            public string InstallerUrl;
            public string ShaUrl;         // its .sha256 asset: the release is refused without one
            public long Size;
            public DateTime? Published;   // the day GitHub published it
        }

        public static Stage State { get; private set; }
        /// <summary>The newest version found, offered, being downloaded or ready.</summary>
        public static Release Found { get; private set; }
        /// <summary>Every version newer than the running one, the newest first: their news is shown together.</summary>
        public static IReadOnlyList<Release> Newer { get; private set; } = Array.Empty<Release>();
        public static double Share { get; private set; }
        /// <summary>Install asked during the download: it goes in as soon as the download ends.</summary>
        public static bool Waiting { get; private set; }
        public static bool Installing { get; private set; }
        /// <summary>Raised on the UI thread whenever any of the above changes.</summary>
        public static event Action Changed;

        static Dispatcher _ui;
        static DispatcherTimer _timer;
        static string _file;
        static string _expected; // sha256 published next to the installer downloaded
        static string _lastError;
        static readonly HttpClient Http = MakeClient();

        static HttpClient MakeClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("GearScope/" + Current);
            return client;
        }

        static Version Short(Version v) => new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

        static string UpdatesDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GearScope", "updates");

        /// <summary>Whether this run may look for updates: the installed app only.</summary>
        public static bool Enabled()
        {
            if (string.Equals(Environment.GetEnvironmentVariable("GEARSCOPE_UPDATES"), "off", StringComparison.OrdinalIgnoreCase)) return false;
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return Paths.AppDir.StartsWith(programs, StringComparison.OrdinalIgnoreCase);
        }

        public static void Start(Dispatcher ui)
        {
            _ui = ui;
            _timer = new DispatcherTimer(FirstCheck, DispatcherPriority.Background, async (s, e) =>
            {
                _timer.Interval = Every;
                await Check();
            }, ui);
            _timer.Start();
        }

        static void Raise() => Changed?.Invoke();

        /// <summary>Being offline is common: the same problem goes to the log once, not every hour.</summary>
        static void Warn(string where, Exception ex)
        {
            string text = where + ": " + ex.GetType().Name + " " + ex.Message;
            if (text == _lastError) return;
            _lastError = text;
            Log.Write("Update " + text);
        }

        public static async Task Check()
        {
            if (Installing || State == Stage.Downloading) return;
            try
            {
                string json = await Http.GetStringAsync($"https://api.github.com/repos/{Owner}/{Repo}/releases?per_page=30");
                Found_(Pick(ParseReleases(json), Current));
            }
            catch (Exception ex) { Warn("check", ex); }
        }

        /// <summary>A newer version: offered, or downloaded at once when the user already chose to
        /// update (a download that failed, or a version ready that a newer one replaces).</summary>
        static void Found_(List<Release> newer)
        {
            if (newer.Count == 0) return;
            var top = newer[0];
            bool same = Found != null && Found.Version == top.Version;
            if (same && State != Stage.Failed) return;
            bool accepted = State == Stage.Ready || State == Stage.Failed;
            Found = top;
            Newer = newer;
            Share = 0;
            State = Stage.Offered;
            Raise();
            if (accepted) Download();
        }

        /// <summary>The releases newer than <paramref name="current"/> that carry an installer and its
        /// sha256, the newest first.</summary>
        public static List<Release> Pick(IEnumerable<Release> releases, Version current) =>
            releases.Where(r => r.Version > current && r.InstallerUrl != null && r.ShaUrl != null)
                .OrderByDescending(r => r.Version).ToList();

        /// <summary>Reads the answer of the GitHub API (no reflection: the build is trimmed).</summary>
        public static List<Release> ParseReleases(string json)
        {
            var list = new List<Release>();
            using var doc = JsonDocument.Parse(json);
            foreach (var r in doc.RootElement.EnumerateArray())
            {
                if (r.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
                if (r.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) continue;
                string tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) continue;
                var release = new Release { Version = Short(version), Notes = r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "" };
                if (r.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String && p.TryGetDateTime(out var day)) release.Published = day.ToLocalTime();
                var assets = r.TryGetProperty("assets", out var all) && all.ValueKind == JsonValueKind.Array
                    ? all.EnumerateArray().ToList() : new List<JsonElement>();
                foreach (var a in assets)
                {
                    string name = a.GetProperty("name").GetString() ?? "";
                    if (!Regex.IsMatch(name, @"^GearScope-Setup-[\d.]+\.exe$", RegexOptions.IgnoreCase)) continue;
                    release.Installer = name;
                    release.InstallerUrl = a.GetProperty("browser_download_url").GetString();
                    release.Size = a.TryGetProperty("size", out var size) ? size.GetInt64() : 0;
                }
                foreach (var a in assets)
                    if (release.Installer != null && string.Equals(a.GetProperty("name").GetString(), release.Installer + ".sha256", StringComparison.OrdinalIgnoreCase))
                        release.ShaUrl = a.GetProperty("browser_download_url").GetString();
                list.Add(release);
            }
            return list;
        }

        /// <summary>A day written out in <paramref name="language"/> ("6 décembre 2026", "December 6, 2026"); "" without one.</summary>
        public static string LongDate(DateTime? day, string language)
        {
            if (day == null) return "";
            bool fr = language == "fr";
            return day.Value.ToString(fr ? "d MMMM yyyy" : "MMMM d, yyyy", new System.Globalization.CultureInfo(fr ? "fr-FR" : "en-US"));
        }

        /// <summary>The news of one release in <paramref name="language"/>: the list under its heading
        /// ("Nouveautés" / "What's new", as publish.cjs writes them), else the first list.</summary>
        public static List<string> NewsOf(string notes, string language)
        {
            string wanted = language == "fr" ? "nouveautés" : "what's new";
            var sections = new List<(string Heading, List<string> Items)> { ("", new List<string>()) };
            foreach (string raw in (notes ?? "").Split('\n'))
            {
                string line = raw.Trim();
                var heading = Regex.Match(line, @"^#+\s+(.*)$");
                if (heading.Success) { sections.Add((heading.Groups[1].Value.Trim().ToLowerInvariant(), new List<string>())); continue; }
                var item = Regex.Match(line, @"^[-*]\s+(.*)$");
                if (item.Success) sections[^1].Items.Add(item.Groups[1].Value.Trim());
            }
            var withItems = sections.Where(s => s.Items.Count > 0).ToList();
            return (withItems.FirstOrDefault(s => s.Heading.Contains(wanted)).Items ?? withItems.FirstOrDefault().Items) ?? new List<string>();
        }

        /// <summary>The first word of a .sha256 file, as sha256sum and publish.cjs write it.</summary>
        public static string ShaOf(string text) => (text ?? "").Trim().Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? "";

        static string Sha256File(string file)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        /// <summary>Downloads the version found, in the background, and checks it.</summary>
        public static async void Download()
        {
            if (Found == null || Installing || State == Stage.Downloading || State == Stage.Ready) return;
            var release = Found;
            State = Stage.Downloading;
            Share = 0;
            Raise();
            try
            {
                Directory.CreateDirectory(UpdatesDir);
                // Older downloads are of no use any more.
                foreach (string old in Directory.GetFiles(UpdatesDir))
                    if (!string.Equals(Path.GetFileName(old), release.Installer, StringComparison.OrdinalIgnoreCase)) try { File.Delete(old); } catch { }
                string expected = ShaOf(await Http.GetStringAsync(release.ShaUrl));
                if (expected.Length != 64) throw new InvalidDataException("no sha256 next to the installer");
                string part = Path.Combine(UpdatesDir, release.Installer + ".part");
                using (var response = await Http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    long total = response.Content.Headers.ContentLength ?? release.Size;
                    using var source = await response.Content.ReadAsStreamAsync();
                    using var target = File.Create(part);
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    int read, shown = -1;
                    while ((read = await source.ReadAsync(buffer)) > 0)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read));
                        done += read;
                        int percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
                        if (percent == shown) continue;
                        shown = percent;
                        Share = percent / 100.0;
                        Raise();
                    }
                }
                string actual = await Task.Run(() => Sha256File(part));
                if (actual != expected) throw new InvalidDataException("the installer downloaded is not the one published (sha256 " + actual + ")");
                string file = Path.Combine(UpdatesDir, release.Installer);
                File.Move(part, file, true);
                _file = file;
                _expected = expected;
                State = Stage.Ready;
                Share = 1;
                Log.Write("Update " + release.Version + " downloaded and checked");
                bool wanted = Waiting;
                Waiting = false;
                Raise();
                if (wanted) App.Instance.InstallUpdate();
            }
            catch (Exception ex)
            {
                Warn("download", ex);
                State = Stage.Failed;
                Waiting = false;
                Raise();
            }
        }

        /// <summary>"Installer et redémarrer" while the version is offered or downloading: the install
        /// waits for the end of the download. False when there is nothing to wait for.</summary>
        public static bool Wait()
        {
            if (State == Stage.Offered) Download();
            if (State != Stage.Downloading) return false;
            Waiting = true;
            Raise();
            return true;
        }

        public static void StopWaiting()
        {
            Waiting = false;
            Raise();
        }

        /// <summary>
        /// Starts the installer of the version downloaded, checked again from the disk. It shows its
        /// progress (/SILENT, no pages), closes this app and opens GearScope again at its end, unless
        /// <paramref name="relaunch"/> is false (the app was quit). True when it started: the caller quits.
        /// </summary>
        public static bool Install(bool relaunch)
        {
            if (Installing) return true;
            if (State != Stage.Ready || _file == null || !File.Exists(_file)) return false;
            try
            {
                // It may have waited for days on the disk: checked again against the published sha256.
                if (Sha256File(_file) != _expected) throw new InvalidDataException("the installer changed on the disk");
            }
            catch (Exception ex)
            {
                Warn("install", ex);
                State = Stage.Failed;
                Raise();
                return false;
            }
            var start = new ProcessStartInfo(_file, "/SILENT /SUPPRESSMSGBOXES /NORESTART" + (relaunch ? "" : " /RELAUNCH=0")) { UseShellExecute = true };
            if (!Elevation.IsAdmin) start.Verb = "runas";
            try { Process.Start(start); }
            catch (Win32Exception ex)
            {
                // The UAC prompt was refused: nothing changes, the update stays ready.
                Warn("install", ex);
                return false;
            }
            Installing = true;
            Log.Write("Update " + Found.Version + ": installer started" + (relaunch ? "" : " (no relaunch)"));
            return true;
        }

        /// <summary>Test mode (--snapshot): shows a state without any network.</summary>
        public static void Pretend(Stage state, Release release, double share = 0, bool waiting = false, IReadOnlyList<Release> newer = null)
        {
            Found = release;
            Newer = newer ?? (release == null ? Array.Empty<Release>() : new[] { release });
            State = state;
            Share = share;
            Waiting = waiting;
            Raise();
        }
    }
}
