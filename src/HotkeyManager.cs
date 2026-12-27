using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AgentsPlugin
{
    /// <summary>
    /// Zero-polling Win32 global hotkey listener (WM_HOTKEY via RegisterHotKey).
    /// </summary>
    public sealed class GlobalHotkeyManager : NativeWindow, IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const int WM_HOTKEY = 0x0312;
        private const int HotkeyId = 0x4147; // "AG"
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_WIN = 0x0008;
        private const uint MOD_NOREPEAT = 0x4000;

        public static readonly string[] PresetCombos = new[]
        {
            "Ctrl+Shift+A",
            "Ctrl+Shift+U",
            "Ctrl+Alt+A"
        };

        private readonly Action _onPressed;
        private bool _registered;
        private bool _disposed;
        public string ActiveCombo { get; private set; }

        public GlobalHotkeyManager(Action onPressed)
        {
            _onPressed = onPressed;
            ActiveCombo = "";
            CreateHandle(new CreateParams());
        }

        public static bool TryParseCombo(string combo, out uint modifiers, out uint vk)
        {
            modifiers = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(combo)) return false;
            string[] parts = combo.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;

            for (int i = 0; i < parts.Length; i++)
            {
                string tok = parts[i].Trim().ToUpperInvariant();
                if (tok == "CTRL" || tok == "CONTROL") modifiers |= MOD_CONTROL;
                else if (tok == "SHIFT") modifiers |= MOD_SHIFT;
                else if (tok == "ALT") modifiers |= MOD_ALT;
                else if (tok == "WIN") modifiers |= MOD_WIN;
                else if (tok.Length == 1 && tok[0] >= 'A' && tok[0] <= 'Z') vk = tok[0];
                else if (tok.Length == 1 && tok[0] >= '0' && tok[0] <= '9') vk = tok[0];
                else return false;
            }
            return modifiers != 0 && vk != 0;
        }

        public bool Register(string combo)
        {
            Unregister();
            uint mods, vk;
            if (!TryParseCombo(combo, out mods, out vk)) return false;
            if (RegisterHotKey(Handle, HotkeyId, mods | MOD_NOREPEAT, vk))
            {
                _registered = true;
                ActiveCombo = combo;
                return true;
            }
            ActiveCombo = "";
            return false;
        }

        public void Unregister()
        {
            if (_registered && Handle != IntPtr.Zero)
            {
                try { UnregisterHotKey(Handle, HotkeyId); } catch { }
                _registered = false;
            }
            ActiveCombo = "";
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HotkeyId && _onPressed != null)
            {
                _onPressed();
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unregister();
            DestroyHandle();
        }
    }
}
