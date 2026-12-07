using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace GearScope
{
    /// <summary>
    /// Colour themes: a background and a main colour, chosen apart, the same lists as ClipShelf and
    /// FileDeck (src/shared/themes.mjs there). Colours are RRGGBB or RRGGBBAA. Exposed as resources
    /// "C.Key" (Color) and "B.Key" (frozen SolidColorBrush), used with DynamicResource.
    /// </summary>
    public static class Theme
    {
        /// <summary>"Auto" follows the Windows light / dark mode: Grey or Light.</summary>
        public const string Auto = "auto";
        public static readonly string[] Bases = { Auto, "grey", "oled", "ocean", "pastel", "mono", "light" };
        public static readonly string[] Accents = { "cyan", "blue", "violet", "pink", "red", "orange", "green", "yellow", "white" };
        public const string DefaultBase = "grey";
        public const string DefaultAccent = "cyan";

        sealed class Background
        {
            public bool Light;           // drawn on a light scheme (window frame, deeper colours)
            public string Status;        // the colours of kinds of things it uses
            public bool Soft;            // takes the soft shade of the main colour (Pastel)
            public Dictionary<string, string> Colors;
        }

        static Dictionary<string, string> Surfaces(string bg, string surface, string alt, string text, string dim, string off, string border, string track, string hover) =>
            new Dictionary<string, string>
            {
                ["Bg"] = bg, ["Surface"] = surface, ["SurfaceAlt"] = alt, ["Text"] = text, ["Dim"] = dim, ["Off"] = off,
                ["Border"] = border, ["Track"] = track, ["Hover"] = hover,
            };

        static readonly Dictionary<string, Background> Backgrounds = new Dictionary<string, Background>
        {
            ["grey"] = new Background { Status = "dark", Colors = Surfaces("161618", "1E1E21", "28282C", "ECECEE", "9A9AA3", "56565D", "FFFFFF1A", "FFFFFF1A", "FFFFFF12") },
            ["oled"] = new Background { Status = "dark", Colors = Surfaces("000000", "0A0A0B", "141416", "F5F5F5", "8A8A8F", "45454A", "FFFFFF17", "FFFFFF1A", "FFFFFF10") },
            ["ocean"] = new Background { Status = "ocean", Colors = Surfaces("0A1628", "0F1E36", "142744", "E6F1FF", "7E93B0", "3D4C63", "38BDF826", "FFFFFF1A", "FFFFFF12") },
            ["pastel"] = new Background { Status = "pastel", Soft = true, Colors = Surfaces("15161E", "1C1E29", "232634", "F5F5FA", "9CA0B5", "50566A", "FFFFFF1F", "FFFFFF1A", "FFFFFF12") },
            ["mono"] = new Background { Status = "mono", Colors = Surfaces("0D0D0F", "161618", "1E1E21", "F4F4F5", "8B8B93", "52525B", "FFFFFF1A", "FFFFFF1A", "FFFFFF12") },
            ["light"] = new Background { Light = true, Status = "light", Colors = Surfaces("EEF0F3", "FFFFFF", "F4F5F7", "17191E", "5C6370", "A2A8B3", "00000021", "00000017", "0000000D") },
        };

        static Dictionary<string, string> Kinds(string cpu, string gpu, string ram, string net, string disk, string charge, string ok, string warn, string low, string liked) =>
            new Dictionary<string, string>
            {
                ["Cpu"] = cpu, ["Gpu"] = gpu, ["Ram"] = ram, ["Net"] = net, ["Disk"] = disk, ["Charge"] = charge,
                ["Ok"] = ok, ["Warn"] = warn, ["Low"] = low, ["Liked"] = liked,
            };

        // The colours of kinds of things (CPU, GPU, battery…): bright on dark, deeper on light.
        static readonly Dictionary<string, Dictionary<string, string>> Status = new Dictionary<string, Dictionary<string, string>>
        {
            ["dark"] = Kinds("818CF8", "22D3EE", "F472B6", "FB923C", "2DD4BF", "60A5FA", "4ADE80", "FBBF24", "F87171", "F472B6"),
            ["light"] = Kinds("4F46E5", "0891B2", "DB2777", "EA580C", "0D9488", "2563EB", "16A34A", "B45309", "DC2626", "DB2777"),
            ["ocean"] = Kinds("60A5FA", "22D3EE", "A78BFA", "38BDF8", "2DD4BF", "60A5FA", "34D399", "FBBF24", "F87171", "F472B6"),
            ["pastel"] = Kinds("A5B4FC", "9DE7F5", "F9A8D4", "FDBA74", "99F6E4", "93C5FD", "86EFAC", "FDE68A", "FCA5A5", "F9A8D4"),
            // Greys of different lightness, so graphs stay apart; warnings keep their colour.
            ["mono"] = Kinds("E4E4E7", "C4C4C9", "A1A1AA", "D4D4D8", "B4B4BB", "D4D4D8", "E4E4E7", "FCD34D", "F87171", "F4F4F5"),
        };

        // Each main colour: its shade on dark backgrounds, on Light, and on Pastel.
        static readonly Dictionary<string, (string Dark, string Light, string Soft)> Shades = new Dictionary<string, (string, string, string)>
        {
            ["cyan"] = ("22D3EE", "0891B2", "9DE7F5"), ["blue"] = ("60A5FA", "2563EB", "93C5FD"),
            ["violet"] = ("A78BFA", "7C3AED", "C4B5FD"), ["pink"] = ("F472B6", "DB2777", "F9A8D4"),
            ["red"] = ("F87171", "DC2626", "FCA5A5"), ["orange"] = ("FB923C", "EA580C", "FDBA74"),
            ["green"] = ("4ADE80", "16A34A", "86EFAC"), ["yellow"] = ("FACC15", "A16207", "FDE68A"),
            ["white"] = ("E4E4E7", "3F3F46", "F4F4F5"),
        };

        // The themes of 1.1.0 and before, each a background and a colour: what a user had chosen stays close.
        static readonly Dictionary<string, (string Base, string Accent)> OldThemes = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Default"] = ("grey", "cyan"), ["Pastel"] = ("pastel", "cyan"), ["Ocean"] = ("ocean", "cyan"),
            ["Mono"] = ("mono", "white"), ["Light"] = ("light", "cyan"), ["Auto"] = (Auto, "cyan"),
        };

        /// <summary>The background drawn now (never "auto").</summary>
        public static string Current { get; private set; } = DefaultBase;
        /// <summary>The background the user picked (can be "auto").</summary>
        public static string Selected { get; private set; } = DefaultBase;
        /// <summary>The main colour the user picked.</summary>
        public static string Accent { get; private set; } = DefaultAccent;
        public static bool IsLight => Backgrounds[Current].Light;
        public static event Action Changed;

        /// <summary>A background and a colour that exist, from anything saved (old theme names included).</summary>
        public static (string Base, string Accent) Resolve(string theme, string accent)
        {
            bool known = theme != null && Array.IndexOf(Bases, theme) >= 0;
            (string Base, string Accent)? old = !known && theme != null && OldThemes.TryGetValue(theme, out var o) ? o : null;
            string b = known ? theme : old?.Base ?? DefaultBase;
            string a = accent != null && Shades.ContainsKey(accent) ? accent : old?.Accent ?? DefaultAccent;
            return (b, a);
        }

        /// <summary>The background drawn for a chosen one: "auto" is Grey or Light, as Windows is.</summary>
        public static string Shown(string theme, bool? light = null)
        {
            string b = Resolve(theme, null).Base;
            return b == Auto ? ((light ?? WindowsLight) ? "light" : "grey") : b;
        }

        /// <summary>The hex of a main colour on a background.</summary>
        static string AccentOn(string shown, string accent)
        {
            var bg = Backgrounds[shown];
            var shade = Shades[accent];
            return bg.Soft ? shade.Soft : bg.Light ? shade.Light : shade.Dark;
        }

        /// <summary>Every colour of a background with a main colour.</summary>
        static Dictionary<string, string> Palette(string shown, string accent)
        {
            var bg = Backgrounds[shown];
            var all = new Dictionary<string, string>(bg.Colors);
            foreach (var kv in Status[bg.Status]) all[kv.Key] = kv.Value;
            all["Accent"] = AccentOn(shown, accent);
            // Text on the main colour: dark on the bright shades of dark backgrounds, white on the deep ones.
            all["OnAccent"] = bg.Light ? "FFFFFF" : bg.Colors["Bg"] == "000000" ? "000000" : "0D0E11";
            return all;
        }

        public static void Apply(string theme, string accent)
        {
            var (b, a) = Resolve(theme, accent);
            Selected = b;
            Accent = a;
            Current = Shown(b);
            var res = Application.Current.Resources;
            foreach (var kv in Palette(Current, a))
            {
                var c = Parse(kv.Value);
                res["C." + kv.Key] = c;
                var brush = new SolidColorBrush(c);
                brush.Freeze();
                res["B." + kv.Key] = brush;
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

        /// <summary>Follows the Windows light / dark switch: re-applies "auto". No polling, Windows
        /// sends the change.</summary>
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
                    if (Selected == Auto) Apply(Auto, Accent);
                }));
            };
        }

        /// <summary>A colour of a background (old theme names accepted, "auto" as Windows is), with
        /// the main colour picked now.</summary>
        /// <summary>Every colour drawn now, as RRGGBB or RRGGBBAA: the phone page takes them (Remote).</summary>
        public static Dictionary<string, string> CurrentPalette() => Palette(Current, Accent);

        public static Color Swatch(string theme, string key) => Parse(Palette(Shown(theme), Accent)[key]);

        /// <summary>The shade of a main colour on a background, for the previews of the settings.</summary>
        public static Color AccentSwatch(string theme, string accent) => Parse(AccentOn(Shown(theme), Resolve(null, accent).Accent));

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
