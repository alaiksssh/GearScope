using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace GearScope
{
    /// <summary>
    /// Color palettes, same as the Rainmeter skins (@Resources\Themes\*.inc).
    /// Colors are RRGGBB or RRGGBBAA (Rainmeter order). Exposed as resources
    /// "C.Key" (Color) and "B.Key" (frozen SolidColorBrush), used with DynamicResource.
    /// </summary>
    public static class Theme
    {
        public static readonly string[] Names = { "Default", "Pastel", "Ocean", "Mono", "Light" };

        static readonly Dictionary<string, Dictionary<string, string>> Palettes = new Dictionary<string, Dictionary<string, string>>
        {
            ["Default"] = new Dictionary<string, string>
            {
                ["Bg"] = "0D0F14", ["Surface"] = "141720", ["SurfaceAlt"] = "1B1F2A", ["Border"] = "FFFFFF1A",
                ["Text"] = "F2F4F8", ["Dim"] = "8A93A6", ["Track"] = "FFFFFF1A", ["Hover"] = "FFFFFF14",
                ["Cpu"] = "818CF8", ["Gpu"] = "22D3EE", ["Ram"] = "F472B6", ["Net"] = "FB923C", ["Disk"] = "2DD4BF",
                ["Off"] = "4B5365", ["Charge"] = "60A5FA", ["Ok"] = "4ADE80", ["Warn"] = "FBBF24", ["Low"] = "F87171",
                ["Accent"] = "22D3EE", ["Liked"] = "F472B6", ["OnAccent"] = "0D0F14"
            },
            ["Pastel"] = new Dictionary<string, string>
            {
                ["Bg"] = "15161E", ["Surface"] = "1C1E29", ["SurfaceAlt"] = "232634", ["Border"] = "FFFFFF1F",
                ["Text"] = "F5F5FA", ["Dim"] = "9CA0B5", ["Track"] = "FFFFFF1A", ["Hover"] = "FFFFFF14",
                ["Cpu"] = "A5B4FC", ["Gpu"] = "9DE7F5", ["Ram"] = "F9A8D4", ["Net"] = "FDBA74", ["Disk"] = "99F6E4",
                ["Off"] = "50566A", ["Charge"] = "93C5FD", ["Ok"] = "86EFAC", ["Warn"] = "FDE68A", ["Low"] = "FCA5A5",
                ["Accent"] = "9DE7F5", ["Liked"] = "F9A8D4", ["OnAccent"] = "15161E"
            },
            ["Ocean"] = new Dictionary<string, string>
            {
                ["Bg"] = "0A1628", ["Surface"] = "0F1E36", ["SurfaceAlt"] = "142744", ["Border"] = "38BDF826",
                ["Text"] = "E6F1FF", ["Dim"] = "7E93B0", ["Track"] = "FFFFFF1A", ["Hover"] = "FFFFFF14",
                ["Cpu"] = "60A5FA", ["Gpu"] = "22D3EE", ["Ram"] = "A78BFA", ["Net"] = "38BDF8", ["Disk"] = "2DD4BF",
                ["Off"] = "3D4C63", ["Charge"] = "60A5FA", ["Ok"] = "34D399", ["Warn"] = "FBBF24", ["Low"] = "F87171",
                ["Accent"] = "38BDF8", ["Liked"] = "F472B6", ["OnAccent"] = "0A1628"
            },
            ["Mono"] = new Dictionary<string, string>
            {
                ["Bg"] = "0D0D0F", ["Surface"] = "161618", ["SurfaceAlt"] = "1E1E21", ["Border"] = "FFFFFF1A",
                ["Text"] = "F4F4F5", ["Dim"] = "8B8B93", ["Track"] = "FFFFFF1A", ["Hover"] = "FFFFFF14",
                ["Cpu"] = "E4E4E7", ["Gpu"] = "E4E4E7", ["Ram"] = "E4E4E7", ["Net"] = "E4E4E7", ["Disk"] = "E4E4E7",
                ["Off"] = "52525B", ["Charge"] = "D4D4D8", ["Ok"] = "E4E4E7", ["Warn"] = "FCD34D", ["Low"] = "F87171",
                ["Accent"] = "E4E4E7", ["Liked"] = "F4F4F5", ["OnAccent"] = "0D0D0F"
            },
            ["Light"] = new Dictionary<string, string>
            {
                ["Bg"] = "EEF0F4", ["Surface"] = "FFFFFF", ["SurfaceAlt"] = "F5F6F8", ["Border"] = "0000001A",
                ["Text"] = "15181E", ["Dim"] = "5F6878", ["Track"] = "0000001A", ["Hover"] = "0000000D",
                ["Cpu"] = "6366F1", ["Gpu"] = "0891B2", ["Ram"] = "DB2777", ["Net"] = "EA580C", ["Disk"] = "0D9488",
                ["Off"] = "A0A7B4", ["Charge"] = "2563EB", ["Ok"] = "16A34A", ["Warn"] = "D97706", ["Low"] = "DC2626",
                ["Accent"] = "0891B2", ["Liked"] = "DB2777", ["OnAccent"] = "FFFFFF"
            },
        };

        /// <summary>"Auto": follows the Windows light / dark mode (Light or Default).</summary>
        public const string Auto = "Auto";
        /// <summary>The palette in use (never "Auto").</summary>
        public static string Current { get; private set; } = "Default";
        /// <summary>What the user picked (can be "Auto").</summary>
        public static string Selected { get; private set; } = "Default";
        public static bool IsLight => Current == "Light";
        public static event Action Changed;

        public static void Apply(string name)
        {
            if (name != Auto && (name == null || !Palettes.ContainsKey(name))) name = "Default";
            Selected = name;
            if (name == Auto) name = WindowsLight ? "Light" : "Default";
            Current = name;
            var res = Application.Current.Resources;
            foreach (var kv in Palettes[name])
            {
                var c = Parse(kv.Value);
                res["C." + kv.Key] = c;
                var b = new SolidColorBrush(c);
                b.Freeze();
                res["B." + kv.Key] = b;
            }
            Changed?.Invoke();
        }

        /// <summary>Windows "app mode" is light.</summary>
        public static bool WindowsLight => ReadPersonalize("AppsUseLightTheme");

        static bool ReadPersonalize(string value)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return k?.GetValue(value) is int v && v == 1;
            }
            catch { return false; }
        }

        static bool _watching;

        /// <summary>Follows the Windows light / dark switch: re-applies "Auto" (and the skins
        /// theme). No polling, Windows sends the change.</summary>
        public static void WatchWindows()
        {
            if (_watching) return;
            _watching = true;
            var ui = Application.Current.Dispatcher;
            bool apps = WindowsLight;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
                ui.BeginInvoke(new Action(() =>
                {
                    bool a = WindowsLight;
                    if (a == apps) return;
                    apps = a;
                    if (Selected == Auto) Apply(Auto);
                }));
            };
        }

        public static Color Swatch(string theme, string key) => Parse(Palettes[theme][key]);

        public static Color Parse(string s)
        {
            byte r = byte.Parse(s.Substring(0, 2), NumberStyles.HexNumber);
            byte g = byte.Parse(s.Substring(2, 2), NumberStyles.HexNumber);
            byte b = byte.Parse(s.Substring(4, 2), NumberStyles.HexNumber);
            byte a = s.Length >= 8 ? byte.Parse(s.Substring(6, 2), NumberStyles.HexNumber) : (byte)255;
            return Color.FromArgb(a, r, g, b);
        }

        public static Brush Brush(string key) =>
            Application.Current?.Resources["B." + key] as Brush ?? Brushes.Gray;
    }
}
