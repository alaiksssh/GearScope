using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace GearScope
{
    /// <summary>
    /// Global keyboard shortcuts (RegisterHotKey on a message-only window): they work in
    /// any app, games included. Shortcuts are stored as text, e.g. "Ctrl+Alt+M"; "" = none.
    /// </summary>
    public static class Hotkeys
    {
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
        const int WM_HOTKEY = 0x0312;

        public const int Widgets = 1, App = 2, Overlay = 3;

        static HwndSource _src;
        static readonly Dictionary<int, Action> Actions = new Dictionary<int, Action>();
        static readonly HashSet<int> Registered = new HashSet<int>();

        static void Init()
        {
            if (_src != null) return;
            var p = new HwndSourceParameters("GearScope hotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 };   // HWND_MESSAGE
            _src = new HwndSource(p);
            _src.AddHook(Hook);
        }

        static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && Actions.TryGetValue(wParam.ToInt32(), out var a))
            {
                handled = true;
                try { a(); } catch (Exception ex) { Log.Error("hotkey", ex); }
            }
            return IntPtr.Zero;
        }

        /// <summary>Registers (or clears, with "") a shortcut. False = taken by another app.</summary>
        public static bool Set(int id, string combo, Action action)
        {
            Init();
            if (Registered.Remove(id)) UnregisterHotKey(_src.Handle, id);
            Actions[id] = action;
            if (!TryParse(combo, out var mods, out var key)) return string.IsNullOrEmpty(combo);
            uint m = MOD_NOREPEAT;
            if (mods.HasFlag(ModifierKeys.Alt)) m |= MOD_ALT;
            if (mods.HasFlag(ModifierKeys.Control)) m |= MOD_CONTROL;
            if (mods.HasFlag(ModifierKeys.Shift)) m |= MOD_SHIFT;
            if (mods.HasFlag(ModifierKeys.Windows)) m |= MOD_WIN;
            bool ok = RegisterHotKey(_src.Handle, id, m, (uint)KeyInterop.VirtualKeyFromKey(key));
            if (ok) Registered.Add(id);
            return ok;
        }

        /// <summary>Stops one shortcut for a moment (while a new one is typed).</summary>
        public static void Suspend(int id)
        {
            if (_src != null && Registered.Remove(id)) UnregisterHotKey(_src.Handle, id);
        }

        public static string Format(ModifierKeys mods, Key key)
        {
            var parts = new List<string>();
            if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(KeyName(key));
            return string.Join("+", parts);
        }

        static string KeyName(Key k)
        {
            if (k >= Key.D0 && k <= Key.D9) return ((int)(k - Key.D0)).ToString();
            if (k >= Key.NumPad0 && k <= Key.NumPad9) return "Num" + (int)(k - Key.NumPad0);
            return k.ToString();
        }

        public static bool TryParse(string combo, out ModifierKeys mods, out Key key)
        {
            mods = ModifierKeys.None;
            key = Key.None;
            if (string.IsNullOrWhiteSpace(combo)) return false;
            foreach (var raw in combo.Split('+').Select(s => s.Trim()))
            {
                switch (raw.ToLowerInvariant())
                {
                    case "ctrl": mods |= ModifierKeys.Control; continue;
                    case "alt": mods |= ModifierKeys.Alt; continue;
                    case "shift": mods |= ModifierKeys.Shift; continue;
                    case "win": mods |= ModifierKeys.Windows; continue;
                }
                if (raw.Length == 1 && char.IsDigit(raw[0])) key = Key.D0 + (raw[0] - '0');
                else if (raw.StartsWith("Num") && raw.Length == 4 && char.IsDigit(raw[3])) key = Key.NumPad0 + (raw[3] - '0');
                else if (!Enum.TryParse(raw, true, out key)) return false;
            }
            return key != Key.None && mods != ModifierKeys.None;
        }
    }
}
