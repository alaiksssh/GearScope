using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace GearScope
{
    /// <summary>
    /// Remembers what GearScope installed by itself (HKLM\SOFTWARE\GearScope) and removes
    /// all of it on uninstall ("GearScope.exe --uninstall", run by the Inno Setup uninstaller):
    /// scheduled tasks, Rainmeter skins, Rainmeter, PawnIO (only when they were not there before),
    /// settings and history. Things that were already on the PC are left alone.
    /// </summary>
    public static class Uninstaller
    {
        const string Key = @"SOFTWARE\GearScope";
        // The app was called PeriphMonitor up to 1.0.11: what it remembered is read there too.
        const string OldKey = @"SOFTWARE\PeriphMonitor";
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6B1E4C2A-8F3D-4E7B-9A51-2C7D0E9F4A63}_is1";

        public static void Flag(string name, string value = "1")
        {
            try { using var k = Registry.LocalMachine.CreateSubKey(Key); k.SetValue(name, value); }
            catch (Exception ex) { Log.Error("flag " + name, ex); }
        }

        static string GetFlag(string name)
        {
            foreach (string key in new[] { Key, OldKey })
            {
                try
                {
                    using var k = Registry.LocalMachine.OpenSubKey(key);
                    if (k?.GetValue(name) is string value) return value;
                }
                catch { }
            }
            return null;
        }

        /// <summary>The Inno Setup uninstaller of the installed app (null when not installed by the setup).</summary>
        public static string UninstallerExe
        {
            get
            {
                try
                {
                    using var k = Registry.LocalMachine.OpenSubKey(UninstallKey);
                    string s = (k?.GetValue("UninstallString") as string)?.Trim('"');
                    return s != null && File.Exists(s) ? s : null;
                }
                catch { return null; }
            }
        }

        static void Run(string exe, string args, int timeoutMs = 120000)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
                p?.WaitForExit(timeoutMs);
            }
            catch (Exception ex) { Log.Error("run " + exe, ex); }
        }

        static void Kill(string name)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { if (p.Id != Environment.ProcessId) { p.Kill(true); p.WaitForExit(5000); } } catch { }
                finally { p.Dispose(); }
            }
        }

        static void DeleteDir(string dir)
        {
            for (int i = 0; i < 5 && Directory.Exists(dir); i++)
            {
                try { Directory.Delete(dir, true); }
                catch { Thread.Sleep(700); }
            }
        }

        /// <summary>Stops the PowerShell collectors started by the skins.</summary>
        static void KillCollectors()
        {
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'powershell.exe'");
                foreach (System.Management.ManagementObject p in s.Get())
                {
                    string cmd = p["CommandLine"] as string ?? "";
                    if (cmd.Contains("PeriphMonitor-Collector") || cmd.Contains("Media-Collector"))
                        try { Process.GetProcessById(Convert.ToInt32(p["ProcessId"])).Kill(); } catch { }
                }
            }
            catch { }
        }

        public static void Cleanup()
        {
            Log.Write("Uninstall: start");
            Kill("GearScope");
            Kill("PeriphMonitor");
            Elevation.Unregister();

            // Rainmeter skins we copied (only when the folder did not exist before)
            string skinDir = GetFlag("SkinsDir");
            if (Skins.RainmeterRunning)
            {
                Skins.Bang("!DeactivateConfig \"" + Skins.PlayerConfig + "\"");
                Skins.Bang("!DeactivateConfig \"" + Skins.BarConfig + "\"");
                Thread.Sleep(1500);
            }
            KillCollectors();
            if (!string.IsNullOrEmpty(skinDir)) DeleteDir(skinDir);

            // Rainmeter, when GearScope installed it
            if (GetFlag("InstalledRainmeter") == "1")
            {
                string exe = Skins.RainmeterExe;
                Kill("Rainmeter");
                if (exe != null)
                {
                    string dir = Path.GetDirectoryName(exe);
                    string uninst = Path.Combine(dir, "uninst.exe");
                    if (File.Exists(uninst)) Run(uninst, "/S _?=" + dir);
                    DeleteDir(dir);
                }
                DeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rainmeter"));
                if (GetFlag("RainmeterDocs") == "1")
                    DeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rainmeter"));
                try { Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)?.DeleteValue("Rainmeter", false); } catch { }
            }

            // PawnIO sensor driver, when our setup installed it
            if (GetFlag("InstalledPawnIO") == "1")
            {
                string setup = Path.Combine(Paths.Redist, "PawnIO_setup.exe");
                string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "uninstall.exe");
                if (File.Exists(setup)) Run(setup, "-uninstall -silent");
                else if (File.Exists(own)) Run(own, "-silent");
            }

            // settings, history, Spotify login
            DeleteDir(Paths.DataDir);
            DeleteDir(Paths.OldDataDir);
            try { Registry.LocalMachine.DeleteSubKeyTree(Key, false); } catch { }
            try { Registry.LocalMachine.DeleteSubKeyTree(OldKey, false); } catch { }
        }
    }
}
