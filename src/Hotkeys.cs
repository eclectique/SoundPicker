using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace SoundPicker
{
    struct Hotkey
    {
        public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8;

        public readonly uint Modifiers;
        public readonly Keys Key;

        public Hotkey(uint modifiers, Keys key)
        {
            Modifiers = modifiers;
            Key = key;
        }

        public static readonly Hotkey None = new Hotkey(0, Keys.None);

        public bool IsEmpty { get { return Key == Keys.None; } }

        public override string ToString()
        {
            if (IsEmpty) return "None";
            var parts = new List<string>();
            if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
            if ((Modifiers & ModShift) != 0) parts.Add("Shift");
            if ((Modifiers & ModWin) != 0) parts.Add("Win");
            parts.Add(Key >= Keys.D0 && Key <= Keys.D9 ? ((char)('0' + (Key - Keys.D0))).ToString() : Key.ToString());
            return string.Join("+", parts);
        }

        // Reads what ToString writes, e.g. "Ctrl+Alt+S" or "Alt+Space"
        public static Hotkey Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Trim() == "None") return None;
            uint modifiers = 0;
            Keys key = Keys.None;
            foreach (string raw in text.Split('+'))
            {
                string part = raw.Trim();
                switch (part.ToLowerInvariant())
                {
                    case "ctrl": case "control": modifiers |= ModControl; break;
                    case "alt": modifiers |= ModAlt; break;
                    case "shift": modifiers |= ModShift; break;
                    case "win": modifiers |= ModWin; break;
                    default:
                        Keys parsed;
                        if (part.Length == 1 && char.IsDigit(part[0])) key = Keys.D0 + (part[0] - '0');
                        else if (Enum.TryParse(part, true, out parsed)) key = parsed & Keys.KeyCode;
                        break;
                }
            }
            return key == Keys.None ? None : new Hotkey(modifiers, key);
        }
    }

    // A message-only window that receives the global hotkeys wherever the focus is.
    // A low-level keyboard hook catches the combinations first, so they work even when another program
    // (PowerToys Run, a chat app, a window's own Alt+Space menu) has claimed them; the hook swallows the key.
    // RegisterHotKey stays as well: it still works while an elevated window is in front, where the hook isn't called.
    class HotkeyWindow : NativeWindow, IDisposable
    {
        const int WM_HOTKEY = 0x312, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const int WH_KEYBOARD_LL = 13;
        const uint MOD_NOREPEAT = 0x4000, KEYEVENTF_KEYUP = 0x2;
        // An unassigned key, tapped after a swallowed Alt or Win combination so that letting go of Alt doesn't open
        // the window's menu bar and letting go of Win doesn't open Start
        const byte MaskKey = 0xE8;
        readonly Action<int> pressed;
        readonly HashSet<int> registered = new HashSet<int>();
        readonly Dictionary<int, Hotkey> hooked = new Dictionary<int, Hotkey>();
        readonly Dictionary<int, int> held = new Dictionary<int, int>();   // swallowed key that is still down → hotkey id
        readonly NativeMethods.HookProc proc;
        IntPtr hook;

        public HotkeyWindow(Action<int> pressed)
        {
            this.pressed = pressed;
            proc = KeyboardCallback;
            CreateHandle(new CreateParams { Parent = (IntPtr)(-3) /* HWND_MESSAGE */ });
        }

        // False only when the hook isn't available and another program already owns the combination
        public bool Register(int id, Hotkey hotkey)
        {
            Unregister(id);
            if (hotkey.IsEmpty) return true;
            // Installed again after each change of shortcuts, which also puts it ahead of hooks installed since
            if (hook == IntPtr.Zero) hook = NativeMethods.SetWindowsHookEx(WH_KEYBOARD_LL, proc, NativeMethods.GetModuleHandle(null), 0);
            if (hook != IntPtr.Zero) hooked[id] = hotkey;
            if (NativeMethods.RegisterHotKey(Handle, id, hotkey.Modifiers | MOD_NOREPEAT, (uint)hotkey.Key)) registered.Add(id);
            return registered.Contains(id) || hooked.ContainsKey(id);
        }

        public void Unregister(int id)
        {
            if (registered.Remove(id)) NativeMethods.UnregisterHotKey(Handle, id);
            hooked.Remove(id);
        }

        // Also removes the hook, so the settings dialog can capture any combination
        public void UnregisterAll()
        {
            foreach (int id in new List<int>(registered)) Unregister(id);
            hooked.Clear();
            held.Clear();
            if (hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        // Whether the key of this shortcut is still held down; a swallowed key doesn't show in GetAsyncKeyState
        public bool IsHeld(int id)
        {
            return held.ContainsValue(id);
        }

        // Forgets the keys that are down: while the lock screen or an administrator prompt is in front, letting go isn't seen
        public void ReleaseKeys()
        {
            held.Clear();
        }

        // Runs for every key on this thread's message loop, so it only decides and posts; the action runs afterwards
        IntPtr KeyboardCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && hooked.Count > 0)
            {
                var info = (KeyboardHookInfo)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(KeyboardHookInfo));
                int message = wParam.ToInt32(), vk = (int)info.VkCode;
                if (message == WM_KEYUP || message == WM_SYSKEYUP)
                {
                    if (held.Remove(vk)) return (IntPtr)1;
                }
                else if ((message == WM_KEYDOWN || message == WM_SYSKEYDOWN) && vk != MaskKey)
                {
                    uint modifiers = CurrentModifiers();
                    // Auto-repeat of a shortcut being held; with other modifiers the key-up was missed (e.g. the PC was locked)
                    int heldId;
                    Hotkey heldKey;
                    if (held.TryGetValue(vk, out heldId))
                    {
                        if (hooked.TryGetValue(heldId, out heldKey) && heldKey.Modifiers == modifiers) return (IntPtr)1;
                        held.Remove(vk);
                    }
                    foreach (var pair in hooked)
                    {
                        if ((int)pair.Value.Key != vk || pair.Value.Modifiers != modifiers) continue;
                        held[vk] = pair.Key;
                        if ((modifiers & (Hotkey.ModAlt | Hotkey.ModWin)) != 0)
                        {
                            NativeMethods.keybd_event(MaskKey, 0, 0, UIntPtr.Zero);
                            NativeMethods.keybd_event(MaskKey, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                        }
                        NativeMethods.PostMessage(Handle, WM_HOTKEY, (IntPtr)pair.Key, IntPtr.Zero);
                        return (IntPtr)1;
                    }
                }
            }
            return NativeMethods.CallNextHookEx(hook, code, wParam, lParam);
        }

        static uint CurrentModifiers()
        {
            uint modifiers = 0;
            if (Down(0x11)) modifiers |= Hotkey.ModControl;
            if (Down(0x12)) modifiers |= Hotkey.ModAlt;
            if (Down(0x10)) modifiers |= Hotkey.ModShift;
            if (Down(0x5B) || Down(0x5C)) modifiers |= Hotkey.ModWin;
            return modifiers;
        }

        static bool Down(int vk) { return (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY) pressed(m.WParam.ToInt32());
            else base.WndProc(ref m);
        }

        public void Dispose()
        {
            UnregisterAll();
            DestroyHandle();
        }
    }

    // Shows the combination pressed while it has focus; Backspace or Delete clears it
    class HotkeyBox : TextBox
    {
        Hotkey value = Hotkey.None;

        public HotkeyBox()
        {
            ReadOnly = true;
            ShortcutsEnabled = false;
            BackColor = SystemColors.Window;
            Text = value.ToString();
        }

        public event EventHandler ValueChanged;

        public Hotkey Value
        {
            get { return value; }
            set
            {
                bool changed = !this.value.Equals(value);
                this.value = value;
                Text = value.ToString();
                if (changed && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            Keys modifierKeys = keyData & Keys.Modifiers;
            bool win = ((NativeMethods.GetKeyState(0x5B) | NativeMethods.GetKeyState(0x5C)) & 0x8000) != 0;
            if (key == Keys.Tab) return base.ProcessCmdKey(ref msg, keyData);
            if (modifierKeys == Keys.None && !win)
            {
                if (key == Keys.Back || key == Keys.Delete) { Value = Hotkey.None; return true; }
                if (key == Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
                if (key < Keys.F1 || key > Keys.F24) return true;   // a plain letter would fire while typing anywhere
            }
            if (modifierKeys == Keys.Shift && !win && IsTypingKey(key)) return true;   // and so would a capital letter
            if (key == Keys.ShiftKey || key == Keys.ControlKey || key == Keys.Menu || key == Keys.LWin || key == Keys.RWin) return true;

            uint modifiers = 0;
            if ((modifierKeys & Keys.Control) != 0) modifiers |= Hotkey.ModControl;
            if ((modifierKeys & Keys.Alt) != 0) modifiers |= Hotkey.ModAlt;
            if ((modifierKeys & Keys.Shift) != 0) modifiers |= Hotkey.ModShift;
            if (win) modifiers |= Hotkey.ModWin;
            Value = new Hotkey(modifiers, key);
            return true;
        }

        // Letters, digits, the number pad, space and punctuation
        static bool IsTypingKey(Keys key)
        {
            int vk = (int)key;
            return key >= Keys.A && key <= Keys.Z || key >= Keys.D0 && key <= Keys.D9 || key >= Keys.NumPad0 && key <= Keys.Divide ||
                   key == Keys.Space || vk >= 0xBA && vk <= 0xC0 || vk >= 0xDB && vk <= 0xDF || vk == 0xE2;
        }
    }
}
