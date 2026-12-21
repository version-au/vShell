using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace vShell.Core
{
    /// <summary>
    /// Detects a lone press of the Windows key (pressed and released with no other key in between) through a low-level keyboard hook.
    /// Combinations are left alone, except Win+E while <see cref="TakeWinE"/> says so (another file manager set for Win+E -
    /// <see cref="WinECommand"/>): then E never reaches Windows and <see cref="WinE"/> is raised. A lone press (with <see cref="LoneWin"/>)
    /// or a taken Win+E is "masked" with an unassigned key so Windows itself does not also open its own Start menu.
    /// One hook for both: two would see each other's swallowed keys as a lone press. Must be created and started on the UI thread.
    /// </summary>
    public sealed class WinKeyHook : IDisposable
    {
        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT
        {
            public uint vkCode, scanCode, flags, time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const uint LLKHF_INJECTED = 0x10;
        const byte VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_MASK = 0xE8, VK_E = 0x45;     // 0xE8 is unassigned
        const uint KEYEVENTF_KEYUP = 0x2;

        readonly HookProc _proc;
        readonly Dispatcher _ui;
        IntPtr _hook;
        bool _winDown, _other, _eTaken;

        /// <summary>A lone press: raised on the UI thread (only while <see cref="LoneWin"/>).</summary>
        public event Action Pressed;
        /// <summary>Win+E was taken: raised on the UI thread.</summary>
        public event Action WinE;
        /// <summary>Lone presses are vShell's (a Start menu module uses the Windows key); off = Windows opens its own Start menu.</summary>
        public bool LoneWin { get; set; } = true;
        /// <summary>Asked on each Win+E (in the hook - keep it quick, a cached answer): true = vShell takes it.</summary>
        public Func<bool> TakeWinE { get; set; }

        static void Mask()
        {
            // a key between Win-down and Win-up stops Windows opening its Start menu
            keybd_event(VK_MASK, 0, 0, UIntPtr.Zero);
            keybd_event(VK_MASK, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public WinKeyHook()
        {
            _proc = Callback;
            _ui = Dispatcher.CurrentDispatcher;
        }

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        /// <summary>Is a Windows key really down now (what Windows says, not what the hook remembers)?</summary>
        static bool WinHeld() { return (GetAsyncKeyState(VK_LWIN) & 0x8000) != 0 || (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0; }

        DateTime _installed;

        /// <summary>
        /// Put the hook in again. Windows takes a low-level hook away without a word when it once answers too slowly (a busy moment on
        /// the UI thread) - the Windows key and Win+E would then be Windows' own until a restart. Nobody can ask whether it's still there,
        /// so it is renewed now and then (the owner calls this from a slow timer): cheap, and never in the middle of a press.
        /// </summary>
        public void Renew(TimeSpan every)
        {
            if (_hook == IntPtr.Zero || DateTime.UtcNow - _installed < every) return;
            if (_winDown || _eTaken || WinHeld()) return;
            IntPtr old = _hook;
            IntPtr fresh = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
            if (fresh == IntPtr.Zero) { Log.Write("Windows-key hook: renewing it failed, error " + Marshal.GetLastWin32Error()); return; }
            _hook = fresh;
            _installed = DateTime.UtcNow;
            UnhookWindowsHookEx(old);
        }

        public bool Start()
        {
            if (_hook != IntPtr.Zero) return true;
            _installed = DateTime.UtcNow;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
            {
                Log.Write("Windows-key hook failed: error " + Marshal.GetLastWin32Error());
                return false;
            }
            return true;
        }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0)
                {
                    KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    if ((k.flags & LLKHF_INJECTED) == 0)          // ignore our own masking key and other programs' injected keys
                    {
                        int msg = wParam.ToInt32();
                        bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                        bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                        bool isWin = k.vkCode == VK_LWIN || k.vkCode == VK_RWIN;

                        if (isWin)
                        {
                            if (down)
                            {
                                if (!_winDown) { _winDown = true; _other = false; }
                            }
                            else if (up)
                            {
                                bool lone = _winDown && !_other;
                                _winDown = false;
                                if (lone && LoneWin)
                                {
                                    Mask();
                                    _ui.BeginInvoke(new Action(delegate { Action h = Pressed; if (h != null) h(); }));
                                }
                            }
                        }
                        else if (_winDown && down && !WinHeld())
                        {
                            // the Windows key's release never came (Win+L: the lock screen took it) - it isn't down any more
                            _winDown = false; _eTaken = false;
                        }
                        else if (k.vkCode == VK_E && (_eTaken || (down && _winDown)))
                        {
                            // Win+E for another file manager: E (and its repeats and release) never reaches Windows, one window per press
                            if (down && !_eTaken)
                            {
                                Func<bool> take = TakeWinE;
                                if (take == null || !take()) { _other = true; return CallNextHookEx(_hook, code, wParam, lParam); }
                                _eTaken = true;
                                Mask();
                                _ui.BeginInvoke(new Action(delegate { Action h = WinE; if (h != null) h(); }));
                            }
                            if (up) _eTaken = false;
                            _other = true;
                            return (IntPtr)1;
                        }
                        else if (down && _winDown) _other = true;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Windows-key hook: " + ex.Message); }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
        }
    }
}
