using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GearScope
{
    /// <summary>INotifyPropertyChanged base for view models.</summary>
    public abstract class Bindable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }

        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public static class Paths
    {
        public static readonly string AppDir = AppContext.BaseDirectory;
        static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        /// <summary>The data folder of PeriphMonitor, the app's name up to 1.0.11.</summary>
        public static readonly string OldDataDir = Path.Combine(AppData, "PeriphMonitor");
        /// <summary>What became of the old data folder at this start, for the log (null: nothing to do).</summary>
        public static string DataMove { get; private set; }
        public static readonly string DataDir = PickDataDir();
        public static string Exe => Environment.ProcessPath ?? Path.Combine(AppDir, "GearScope.exe");
        public static string Tool(string name) => Path.Combine(AppDir, "tools", name);
        public static string Redist => Path.Combine(AppDir, "redist");

        static Paths() { try { Directory.CreateDirectory(DataDir); } catch { } }

        /// <summary>
        /// %APPDATA%\GearScope, after moving the PeriphMonitor folder there at the first real start.
        /// Checks and installer commands never move it: they run while PeriphMonitor may still use it,
        /// so they read it where it is. A running PeriphMonitor leaves it in place until the next start.
        /// </summary>
        static string PickDataDir()
        {
            string dir = Path.Combine(AppData, "GearScope");
            if (!Directory.Exists(OldDataDir) || File.Exists(Path.Combine(dir, "settings.json"))) return dir;
            string[] commands = { "--selftest", "--snapshot", "--memtest", "--dump-sensors", "--register-task", "--unregister-task", "--uninstall" };
            if (Environment.GetCommandLineArgs().Any(a => commands.Contains(a.ToLowerInvariant()))) return OldDataDir;
            if (Process.GetProcessesByName("PeriphMonitor").Length > 0) { DataMove = "left in place: PeriphMonitor is running"; return OldDataDir; }
            try
            {
                if (!Directory.Exists(dir))
                {
                    Directory.Move(OldDataDir, dir);
                    DataMove = "moved to " + dir;
                    return dir;
                }
                // A folder made meanwhile (an earlier start that could not move it): the old files join
                // it, and those it already has stay as they are.
                foreach (string entry in Directory.GetFileSystemEntries(OldDataDir))
                {
                    string to = Path.Combine(dir, Path.GetFileName(entry));
                    if (File.Exists(to) || Directory.Exists(to)) continue;
                    if (Directory.Exists(entry)) Directory.Move(entry, to); else File.Move(entry, to);
                }
                try { Directory.Delete(OldDataDir); } catch { }
                DataMove = "merged into " + dir;
                return dir;
            }
            catch (Exception ex)
            {
                DataMove = "not moved (" + ex.GetType().Name + ": " + ex.Message + ")";
                return Directory.Exists(dir) ? dir : OldDataDir;
            }
        }
    }

    public static class Log
    {
        static readonly object Gate = new object();
        static string FilePath => Path.Combine(Paths.DataDir, "app.log");

        public static void Write(string text)
        {
            try
            {
                lock (Gate)
                {
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + text + Environment.NewLine);
                }
            }
            catch { }
        }

        public static void Error(string where, Exception ex) => Write("[" + where + "] " + ex.GetType().Name + ": " + ex.Message);
    }

    public class BlockState
    {
        public double X { get; set; }
        public double Y { get; set; }
        public bool Visible { get; set; } = true;
    }

    public class AppSettings
    {
        /// <summary>The background (Theme.Bases); names of 1.1.0 and before ("Default", "Ocean"…) are read too.</summary>
        public string Theme { get; set; } = "grey";
        /// <summary>The main colour (Theme.Accents).</summary>
        public string Accent { get; set; } = "cyan";
        public Dictionary<string, BlockState> Blocks { get; set; } = new Dictionary<string, BlockState>();
        public bool LayoutLocked { get; set; }
        public bool CloseToTray { get; set; } = true;
        public bool MinimizeToTray { get; set; } = true;
        public bool StartInTray { get; set; } = true;
        /// <summary>Old "eco mode" (refresh every 2 s), turned into <see cref="Refresh"/> = 2 on load.</summary>
        public bool Eco { get; set; }
        /// <summary>Seconds between two reads while something is on screen: 1, 2 or 5.</summary>
        public int Refresh { get; set; } = 1;
        /// <summary>A full-screen game is in front: read every 5 s, nothing the game hides is read.</summary>
        public bool GameMode { get; set; } = true;
        /// <summary>A full-screen app is in front: hide the widgets not kept on top.</summary>
        public bool HideFullscreen { get; set; }
        /// <summary>Notification when a wireless device is fully charged.</summary>
        public bool NotifyFull { get; set; } = true;
        /// <summary>Draw the windows with the graphics card (Direct3D). Off = software rendering,
        /// much less memory; read at start.</summary>
        public bool GpuRender { get; set; }
        /// <summary>In-game overlay (FPS, CPU, GPU...) over full-screen games.</summary>
        public bool OverlayEnabled { get; set; }
        /// <summary>Default overlay; a game can have its own (games.json).</summary>
        public OverlayProfile Overlay { get; set; } = new OverlayProfile();
        public string HotkeyOverlay { get; set; } = "Ctrl+Alt+O";
        public bool WelcomeDismissed { get; set; }
        public bool TrayTipShown { get; set; }
        public double? WinX { get; set; }
        public double? WinY { get; set; }
        public double WinW { get; set; } = 1290;
        public double WinH { get; set; } = 850;
        public bool WinMax { get; set; }
        /// <summary>null = the Windows display language (French or English).</summary>
        public string Language { get; set; }
        /// <summary>Dashboard: block order (packed in columns) and blocks locked in place.</summary>
        public List<string> BlockOrder { get; set; } = new List<string>();
        public List<string> LockedBlocks { get; set; } = new List<string>();
        /// <summary>Widgets: placement grid shown permanently (it also shows while moving one).</summary>
        public bool PlacementGrid { get; set; }
        // desktop bar widget
        public double? CompactX { get; set; }
        public double? CompactY { get; set; }
        public bool CompactTopmost { get; set; }
        public bool CompactOpen { get; set; } = true;
        public bool BarCpu { get; set; } = true;
        public bool BarGpu { get; set; } = true;
        public bool BarRam { get; set; } = true;
        public bool BarDevices { get; set; } = true;
        public bool BarDisk { get; set; } = true;
        public bool BarNet { get; set; }
        public bool BarPing { get; set; }
        /// <summary>Widget size (0.8 - 1.5) and opacity (0.3 - 1).</summary>
        public double CompactScale { get; set; } = 1;
        public double CompactOpacity { get; set; } = 1;
        public double PlayerScale { get; set; } = 1;
        public double PlayerOpacity { get; set; } = 1;
        /// <summary>Global shortcuts ("Ctrl+Alt+W"), "" = none.</summary>
        public string HotkeyWidgets { get; set; } = "Ctrl+Alt+W";
        public string HotkeyApp { get; set; } = "Ctrl+Alt+M";
        /// <summary>Server pinged for the network latency.</summary>
        public string PingHost { get; set; } = "1.1.1.1";
        // music player widget
        public double? PlayerX { get; set; }
        public double? PlayerY { get; set; }
        public bool PlayerTopmost { get; set; }
        public bool PlayerOpen { get; set; } = true;
        public bool UseCoverColor { get; set; } = true;
        /// <summary>Announced battery life (hours) per device name, used before real measures exist.</summary>
        public Dictionary<string, double> RatedHours { get; set; } = new Dictionary<string, double>();
    }

    public static class Settings
    {
        static readonly JsonSerializerOptions Opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        static string FilePath => Path.Combine(Paths.DataDir, "settings.json");
        public static AppSettings Current { get; private set; } = new AppSettings();

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Opts) ?? new AppSettings();
            }
            catch (Exception ex) { Log.Error("settings", ex); Current = new AppSettings(); }
            Current.Blocks ??= new Dictionary<string, BlockState>();
            Current.RatedHours ??= new Dictionary<string, double>();
            Current.BlockOrder ??= new List<string>();
            Current.LockedBlocks ??= new List<string>();
            Current.Overlay ??= new OverlayProfile();
            Current.Overlay.Normalize();
            Current.HotkeyOverlay ??= "";
            if (Current.Eco) { Current.Eco = false; if (Current.Refresh < 2) Current.Refresh = 2; }
            if (Current.Refresh != 1 && Current.Refresh != 2 && Current.Refresh != 5) Current.Refresh = 1;
            if (string.IsNullOrEmpty(Current.Language))
                Current.Language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr" ? "fr" : "en";
        }

        /// <summary>Test mode (--snapshot): nothing is written.</summary>
        public static bool ReadOnly;

        public static void Save()
        {
            if (ReadOnly) return;
            try
            {
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Opts));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) { Log.Error("settings save", ex); }
        }
    }

    /// <summary>
    /// Elevation without UAC prompts: the installer registers a scheduled task
    /// "GearScope" (highest privileges) that starts the app; a second task
    /// "GearScope Autostart" does the same at logon. Full sensors (CPU
    /// temperature, SMART, fans) need admin rights.
    /// </summary>
    public static class Elevation
    {
        public const string TaskName = "GearScope";
        public const string AutoTaskName = "GearScope Autostart";
        /// <summary>The tasks of PeriphMonitor, the app's name up to 1.0.11: replaced by the ones above.</summary>
        static readonly string[] OldTasks = { "PeriphMonitor", "PeriphMonitor Autostart" };

        public static bool IsAdmin
        {
            get
            {
                try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
                catch { return false; }
            }
        }

        public static int Schtasks(string args, int timeoutMs = 10000)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
                {
                    CreateNoWindow = true, UseShellExecute = false,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
            catch { return -1; }
        }

        public static bool TaskExists(string name) => Schtasks("/query /tn \"" + name + "\"") == 0;
        public static bool RunTask() => Schtasks("/run /tn \"" + TaskName + "\"") == 0;

        static string TaskXml(string args, bool logonTrigger)
        {
            string sid = WindowsIdentity.GetCurrent().User?.Value ?? "";
            string exe = System.Security.SecurityElement.Escape(Paths.Exe);
            string dir = System.Security.SecurityElement.Escape(Path.GetDirectoryName(Paths.Exe));
            string trig = logonTrigger
                ? "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + "</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>"
                : "";
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<RegistrationInfo><Description>GearScope (PC and devices monitor)</Description></RegistrationInfo>" +
                trig +
                "<Principals><Principal id=\"Author\"><UserId>" + sid + "</UserId><LogonType>InteractiveToken</LogonType>" +
                "<RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>" +
                "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>" +
                "<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
                "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden>" +
                "<RunOnlyIfIdle>false</RunOnlyIfIdle><WakeToRun>false</WakeToRun>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority></Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>" + exe + "</Command><Arguments>" + args + "</Arguments>" +
                "<WorkingDirectory>" + dir + "</WorkingDirectory></Exec></Actions></Task>";
        }

        static bool CreateTask(string name, string xml)
        {
            string file = Path.Combine(Path.GetTempPath(), "gearscope-task-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(file, xml, Encoding.Unicode);
                return Schtasks("/create /tn \"" + name + "\" /xml \"" + file + "\" /f") == 0;
            }
            finally { try { File.Delete(file); } catch { } }
        }

        /// <summary>Needs admin. Creates the launch task, and the logon task when autostart is on.</summary>
        public static bool Register(bool autostart)
        {
            bool ok = CreateTask(TaskName, TaskXml("--from-task", false));
            SetAutostart(autostart);
            RemoveOldTasks();
            Log.Write("Tasks registered: " + ok + ", autostart " + autostart);
            return ok;
        }

        public static bool SetAutostart(bool on)
        {
            if (on) return CreateTask(AutoTaskName, TaskXml("--autostart", true));
            if (TaskExists(AutoTaskName)) return Schtasks("/delete /tn \"" + AutoTaskName + "\" /f") == 0;
            return true;
        }

        public static void Unregister()
        {
            Schtasks("/delete /tn \"" + TaskName + "\" /f");
            Schtasks("/delete /tn \"" + AutoTaskName + "\" /f");
            RemoveOldTasks();
        }

        static void RemoveOldTasks()
        {
            foreach (string name in OldTasks)
                if (TaskExists(name)) Schtasks("/delete /tn \"" + name + "\" /f");
        }

        /// <summary>Starts a program as the normal (non elevated) desktop user.</summary>
        public static void StartAsUser(string path, string args = null)
        {
            try
            {
                if (IsAdmin && string.IsNullOrEmpty(args))
                {
                    // Explorer starts it with the shell's (non elevated) token
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = false });
                    return;
                }
                Process.Start(new ProcessStartInfo(path, args ?? "") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error("start " + path, ex); }
        }

        public static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }
    }

    public static class Fmt
    {
        public static string Deg(float? c) => c.HasValue && c.Value > 0 ? Math.Round(c.Value) + " °C" : "n/a";

        public static string Bytes(double b)
        {
            if (b >= 1024d * 1024 * 1024 * 1024) return (b / (1024d * 1024 * 1024 * 1024)).ToString("0.0") + " TB";
            if (b >= 1024d * 1024 * 1024) return (b / (1024d * 1024 * 1024)).ToString(b >= 100d * 1024 * 1024 * 1024 ? "0" : "0.0") + " GB";
            if (b >= 1024d * 1024) return (b / (1024d * 1024)).ToString("0") + " MB";
            return (b / 1024d).ToString("0") + " KB";
        }

        public static string Rate(double bytesPerSec)
        {
            double mbit = bytesPerSec * 8 / 1_000_000d;
            if (mbit >= 100) return mbit.ToString("0") + " Mb/s";
            if (mbit >= 1) return mbit.ToString("0.0") + " Mb/s";
            return (bytesPerSec * 8 / 1000d).ToString("0") + " kb/s";
        }

        public static string Duration(double hours)
        {
            if (hours >= 10) return Math.Round(hours) + "h";
            if (hours >= 1)
            {
                int h = (int)Math.Floor(hours);
                int m = (int)Math.Round((hours - h) * 60);
                if (m >= 60) { h++; m = 0; }
                return h + "h" + m.ToString("00");
            }
            return Math.Max(1, (int)Math.Round(hours * 60)) + "min";
        }

        public static string Uptime(TimeSpan t)
        {
            if (t.TotalDays >= 1) return (int)t.TotalDays + "d " + t.Hours + "h " + t.Minutes.ToString("00") + "m";
            return t.Hours + "h " + t.Minutes.ToString("00") + "m";
        }
    }
}
