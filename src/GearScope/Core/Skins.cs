using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GearScope
{
    /// <summary>
    /// The old Rainmeter skins. Since 1.0.10 the app no longer installs Rainmeter or the skins
    /// (the desktop bar and player widgets replace them). Only what is still needed is kept:
    /// hide the skin player when the player widget shows (it would double the Spotify requests),
    /// import the skin's Spotify login, and remove on uninstall what older versions installed.
    /// </summary>
    public static class Skins
    {
        // The skins were installed under the app's old name, PeriphMonitor: they keep it.
        public const string Root = "PeriphMonitor";
        public const string BarConfig = "PeriphMonitor", PlayerConfig = @"PeriphMonitor\Player";

        public static string RainmeterExe
        {
            get
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                        using var k = hk.OpenSubKey(@"SOFTWARE\Rainmeter");
                        var dir = k?.GetValue("") as string;
                        if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "Rainmeter.exe"))) return Path.Combine(dir, "Rainmeter.exe");
                    }
                    catch { }
                }
                string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Rainmeter", "Rainmeter.exe");
                return File.Exists(pf) ? pf : null;
            }
        }

        public static bool RainmeterRunning => Process.GetProcessesByName("Rainmeter").Length > 0;

        static string RainmeterIni => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rainmeter", "Rainmeter.ini");

        public static string SkinsPath
        {
            get
            {
                try
                {
                    if (File.Exists(RainmeterIni))
                    {
                        var m = Regex.Match(File.ReadAllText(RainmeterIni), @"(?m)^SkinPath=(.+?)\s*$");
                        if (m.Success && Directory.Exists(m.Groups[1].Value)) return m.Groups[1].Value.TrimEnd('\\');
                    }
                }
                catch { }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rainmeter", "Skins");
            }
        }

        public static string SkinDir => Path.Combine(SkinsPath, Root);

        static string IniSection(string section)
        {
            try
            {
                if (!File.Exists(RainmeterIni)) return null;
                var text = File.ReadAllText(RainmeterIni);
                var m = Regex.Match(text, @"(?ms)^\[" + Regex.Escape(section) + @"\]\s*$(.*?)(?=^\[|\z)");
                return m.Success ? m.Groups[1].Value : null;
            }
            catch { return null; }
        }

        public static bool IsActive(string config)
        {
            var s = IniSection(config);
            if (s == null) return false;
            var m = Regex.Match(s, @"(?m)^Active=(\d+)");
            return m.Success && m.Groups[1].Value != "0";
        }

        public static void Bang(string bang)
        {
            var exe = RainmeterExe;
            if (exe == null) return;
            try
            {
                using var p = Process.Start(new ProcessStartInfo(exe, bang) { UseShellExecute = false, CreateNoWindow = true });
                p?.WaitForExit(5000);
            }
            catch (Exception ex) { Log.Error("bang", ex); }
        }
    }
}
