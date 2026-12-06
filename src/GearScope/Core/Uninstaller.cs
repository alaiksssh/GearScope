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
    /// scheduled tasks, PawnIO (only when it was not there before), settings and history.
    /// Things that were already on the PC are left alone.
    /// </summary>
    public static class Uninstaller
    {
        const string Key = @"SOFTWARE\GearScope";
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6B1E4C2A-8F3D-4E7B-9A51-2C7D0E9F4A63}_is1";

        public static void Flag(string name, string value = "1")
        {
            try { using var k = Registry.LocalMachine.CreateSubKey(Key); k.SetValue(name, value); }
            catch (Exception ex) { Log.Error("flag " + name, ex); }
        }

        static string GetFlag(string name)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(Key);
                return k?.GetValue(name) as string;
            }
            catch { return null; }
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

        public static void Cleanup()
        {
            Log.Write("Uninstall: start");
            Kill("GearScope");
            Elevation.Unregister();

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
            try { Registry.LocalMachine.DeleteSubKeyTree(Key, false); } catch { }
        }
    }
}
