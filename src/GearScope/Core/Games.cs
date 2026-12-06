using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GearScope
{
    /// <summary>One value of the overlay and how it is shown (like an MSI Afterburner monitoring entry).</summary>
    public class OverlayItem
    {
        public string Id { get; set; }
        public bool On { get; set; }
        /// <summary>text, graph or both.</summary>
        public string Mode { get; set; } = "text";
        /// <summary>Line title; values with the same group share a line. null = the default group, "" = no title.</summary>
        public string Group { get; set; }
        /// <summary>Theme color key (Cpu, Gpu, Warn...), null = the default one.</summary>
        public string Color { get; set; }
        /// <summary>Alarm threshold: the value turns red above it (below it for FPS and battery). null = none.</summary>
        public double? Alarm { get; set; }

        public OverlayItem Clone() => (OverlayItem)MemberwiseClone();
    }

    /// <summary>What the in-game overlay shows and where (the default one, or a game's own).</summary>
    public class OverlayProfile
    {
        /// <summary>Every value, in display order (see <see cref="GameOverlay.Catalog"/>).</summary>
        public List<OverlayItem> Entries { get; set; }
        /// <summary>Old format (1.0.7 / 1.0.8): ids of the values shown. Turned into <see cref="Entries"/>.</summary>
        public List<string> Items { get; set; }
        /// <summary>tl, tr, bl, br (top / bottom, left / right).</summary>
        public string Corner { get; set; } = "tl";
        public bool Horizontal { get; set; }
        public double Scale { get; set; } = 1;
        /// <summary>Background opacity (0 - 1), the text stays opaque.</summary>
        public double Opacity { get; set; } = 0.75;

        /// <summary>Fills the entries (new profile, old format, values added in a new version).</summary>
        public OverlayProfile Normalize()
        {
            var defaults = Items ?? new List<string> { "fps", "low1", "cpu", "cputemp", "gpu", "gputemp", "ram" };
            if (Entries == null)
            {
                Entries = new List<OverlayItem>();
                foreach (var c in GameOverlay.Catalog)
                    Entries.Add(new OverlayItem { Id = c.Id, On = defaults.Contains(c.Id), Alarm = c.Alarm });
            }
            Items = null;
            Entries.RemoveAll(e => e == null || GameOverlay.Find(e.Id) == null);
            foreach (var c in GameOverlay.Catalog)
                if (!Entries.Any(e => e.Id == c.Id)) Entries.Add(new OverlayItem { Id = c.Id, Alarm = c.Alarm });
            foreach (var e in Entries) if (e.Mode != "graph" && e.Mode != "both") e.Mode = "text";
            return this;
        }

        public OverlayProfile Clone()
        {
            Normalize();
            return new OverlayProfile
            {
                Entries = Entries.Select(e => e.Clone()).ToList(), Corner = Corner, Horizontal = Horizontal, Scale = Scale, Opacity = Opacity
            };
        }
    }

    public class GameEntry
    {
        public string Name { get; set; }
        /// <summary>Exe file name in lower case; null for a detected game never played yet.</summary>
        public string Exe { get; set; }
        public string Path { get; set; }
        /// <summary>Install folder (detected games): a running exe inside it is this game.</summary>
        public string Folder { get; set; }
        /// <summary>"Steam", "Epic" or "" (seen in full screen).</summary>
        public string Source { get; set; } = "";
        public DateTime? LastPlayed { get; set; }
        public double Minutes { get; set; }
        /// <summary>Overlay on for this game (when the overlay is on).</summary>
        public bool Overlay { get; set; } = true;
        /// <summary>The game's own overlay; null = the default one.</summary>
        public OverlayProfile Profile { get; set; }
        /// <summary>Removed from the list (not a game): never shown, no overlay.</summary>
        public bool Hidden { get; set; }
    }

    /// <summary>
    /// Games list: every app seen in full screen (except browsers, video players...) plus the
    /// Steam and Epic games installed. Play time is counted while the game is full screen in front.
    /// Stored in %APPDATA%\GearScope\games.json. Used on the UI thread only.
    /// </summary>
    public static class Games
    {
        public static List<GameEntry> List { get; private set; } = new List<GameEntry>();
        public static event Action Changed;
        static string FilePath => System.IO.Path.Combine(Paths.DataDir, "games.json");
        static readonly JsonSerializerOptions Opts = new JsonSerializerOptions { WriteIndented = true };

        /// <summary>Full-screen apps that are not games.</summary>
        static readonly HashSet<string> NotGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "opera_gx.exe", "brave.exe", "vivaldi.exe", "iexplore.exe", "arc.exe",
            "explorer.exe", "applicationframehost.exe", "lockapp.exe", "searchhost.exe", "shellexperiencehost.exe",
            "startmenuexperiencehost.exe", "textinputhost.exe", "systemsettings.exe", "taskmgr.exe", "mmc.exe",
            "vlc.exe", "mpc-hc.exe", "mpc-hc64.exe", "mpc-be64.exe", "mpv.exe", "potplayermini.exe", "potplayermini64.exe", "wmplayer.exe",
            "video.ui.exe", "microsoft.media.player.exe", "photos.exe", "powerpnt.exe", "winword.exe", "excel.exe", "acrord32.exe", "acrobat.exe",
            "discord.exe", "spotify.exe", "obs64.exe", "steam.exe", "steamwebhelper.exe", "epicgameslauncher.exe", "mstsc.exe", "msrdc.exe",
            "vmconnect.exe", "vmware.exe", "virtualbox.exe", "code.exe", "devenv.exe", "gearscope.exe", "rainmeter.exe"
        };

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath)) List = JsonSerializer.Deserialize<List<GameEntry>>(File.ReadAllText(FilePath), Opts) ?? new List<GameEntry>();
            }
            catch (Exception ex) { Log.Error("games", ex); List = new List<GameEntry>(); }
            foreach (var g in List) g.Profile?.Normalize();
        }

        public static void Save()
        {
            if (Settings.ReadOnly) return;
            try
            {
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(List, Opts));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Error("games save", ex); }
        }

        public static void Notify() => Changed?.Invoke();

        /// <summary>The games shown in the list: last played first, then by name.</summary>
        public static IEnumerable<GameEntry> Visible =>
            List.Where(g => !g.Hidden).OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase);

        static GameEntry Find(string exe, string path)
        {
            foreach (var g in List)
            {
                if (g.Exe != null && string.Equals(g.Exe, exe, StringComparison.OrdinalIgnoreCase)) return g;
                if (path != null && !string.IsNullOrEmpty(g.Folder)
                    && path.StartsWith(g.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return g;
            }
            return null;
        }

        /// <summary>A full-screen app came in front: the game (added to the list if new), or null for an app that is not a game.</summary>
        public static GameEntry Started(uint pid)
        {
            string path = ProcessPath(pid);
            string exe = path != null ? System.IO.Path.GetFileName(path) : null;
            if (exe == null || NotGames.Contains(exe)) return null;
            if (path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) return null;
            var g = Find(exe, path);
            if (g == null)
            {
                g = new GameEntry { Name = NiceName(path) };
                List.Add(g);
            }
            g.Exe = exe.ToLowerInvariant();
            g.Path = path;
            g.LastPlayed = DateTime.Now;
            Save();
            Changed?.Invoke();
            return g;
        }

        /// <summary>The game left the front: adds the play time.</summary>
        public static void Stopped(GameEntry g, DateTime since)
        {
            if (g == null) return;
            g.Minutes += Math.Max(0, (DateTime.Now - since).TotalMinutes);
            g.LastPlayed = DateTime.Now;
            Save();
            Changed?.Invoke();
        }

        static string NiceName(string path)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                foreach (var n in new[] { v.FileDescription, v.ProductName })
                    if (!string.IsNullOrWhiteSpace(n) && n.Trim().Length > 2 && !n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return n.Trim();
            }
            catch { }
            // Unreal Engine games: "VALORANT-Win64-Shipping" -> "VALORANT"
            return Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(path), @"-(Win64|Win32|WinGDK)(-(Shipping|Test|Development))?$", "", RegexOptions.IgnoreCase);
        }

        // ---------------- installed games (Steam, Epic) ----------------
        /// <summary>Reads the Steam and Epic libraries (a few small files, run off the UI thread).</summary>
        public static List<GameEntry> ScanInstalled()
        {
            var found = new List<GameEntry>();
            try { ScanSteam(found); } catch (Exception ex) { Log.Error("steam scan", ex); }
            try { ScanEpic(found); } catch (Exception ex) { Log.Error("epic scan", ex); }
            return found;
        }

        /// <summary>Adds the scanned games not in the list yet (UI thread).</summary>
        public static void Merge(List<GameEntry> found)
        {
            bool added = false;
            foreach (var f in found)
            {
                bool known = List.Any(g =>
                    (!string.IsNullOrEmpty(g.Folder) && string.Equals(g.Folder.TrimEnd('\\'), f.Folder?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    || (g.Path != null && f.Folder != null && g.Path.StartsWith(f.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    || (g.Exe != null && f.Exe != null && g.Exe == f.Exe));
                if (known)
                {
                    // a played game found in a library: remember its folder and store
                    var g = List.FirstOrDefault(x => x.Path != null && f.Folder != null && x.Path.StartsWith(f.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
                    if (g != null && string.IsNullOrEmpty(g.Folder)) { g.Folder = f.Folder; g.Source = f.Source; g.Name = f.Name; added = true; }
                    continue;
                }
                List.Add(f);
                added = true;
            }
            if (!added) return;
            Save();
            Changed?.Invoke();
        }

        static void ScanSteam(List<GameEntry> found)
        {
            string steam;
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) steam = k?.GetValue("SteamPath") as string;
            if (string.IsNullOrEmpty(steam)) return;
            steam = steam.Replace('/', '\\');
            var libs = new List<string> { steam };
            string vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string apps = System.IO.Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                {
                    string txt = File.ReadAllText(acf);
                    string name = Regex.Match(txt, "\"name\"\\s+\"([^\"]+)\"").Groups[1].Value;
                    string dir = Regex.Match(txt, "\"installdir\"\\s+\"([^\"]+)\"").Groups[1].Value;
                    if (name.Length == 0 || dir.Length == 0) continue;
                    if (name.Contains("Redistributable") || name.StartsWith("Steamworks") || name.StartsWith("Proton") || name.StartsWith("Steam Linux")) continue;
                    string folder = System.IO.Path.Combine(apps, "common", dir);
                    if (Directory.Exists(folder)) found.Add(new GameEntry { Name = name, Folder = folder, Source = "Steam" });
                }
            }
        }

        static void ScanEpic(List<GameEntry> found)
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(dir)) return;
            foreach (var item in Directory.GetFiles(dir, "*.item"))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(item));
                var r = doc.RootElement;
                string Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                string name = Str("DisplayName"), folder = Str("InstallLocation"), exe = Str("LaunchExecutable");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(exe) || !Directory.Exists(folder)) continue;
                if (r.TryGetProperty("bIsApplication", out var app) && app.ValueKind == JsonValueKind.False) continue;
                string path = System.IO.Path.Combine(folder, exe);
                found.Add(new GameEntry
                {
                    Name = name, Folder = folder, Source = "Epic",
                    Path = File.Exists(path) ? path : null, Exe = File.Exists(path) ? System.IO.Path.GetFileName(path).ToLowerInvariant() : null
                });
            }
        }

        // ---------------- process path (works on protected game processes too) ----------------
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, System.Text.StringBuilder name, ref uint size);

        public static string ProcessPath(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new System.Text.StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }
    }
}
