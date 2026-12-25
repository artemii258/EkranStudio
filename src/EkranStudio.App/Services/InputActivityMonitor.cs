using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EkranStudio.Core.Utils;

namespace EkranStudio.App.Services;

/// <summary>
/// Installs lightweight low-level mouse and keyboard hooks strictly while recording is active
/// to feed click-highlight rings and the optional privacy-safe Keystroke HUD overlay.
/// </summary>
public sealed class InputActivityMonitor : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    private readonly HookProc _mouseProc;
    private readonly HookProc _keyboardProc;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private int _lastVk;
    private long _lastKeyTick;
    private bool _disposed;

    public event Action<int, int, bool>? MouseClicked;
    public event Action<string>? KeystrokeFormatted;

    public InputActivityMonitor()
    {
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;
    }

    public void Start(bool trackClicks, bool trackKeys)
    {
        Stop();
        if (_disposed) return;

        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        IntPtr hMod = curMod is not null ? GetModuleHandle(curMod.ModuleName) : IntPtr.Zero;

        if (trackClicks)
        {
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
        }
        if (trackKeys)
        {
            _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, hMod, 0);
        }
    }

    public void Stop()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
        _lastVk = 0;
        _lastKeyTick = 0;
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
            {
                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                MouseClicked?.Invoke(data.pt.X, data.pt.Y, msg == WM_RBUTTONDOWN);
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg is WM_KEYDOWN or WM_SYSKEYDOWN)
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                int vk = (int)data.vkCode;
                long now = Environment.TickCount64;

                // Filter rapid auto-repeat duplicates
                if (!(vk == _lastVk && now - _lastKeyTick < 90))
                {
                    _lastVk = vk;
                    _lastKeyTick = now;

                    bool ctrl = IsDown(0x11) || IsDown(0xA2) || IsDown(0xA3);
                    bool alt = IsDown(0x12) || IsDown(0xA4) || IsDown(0xA5);
                    bool shift = IsDown(0x10) || IsDown(0xA0) || IsDown(0xA1);
                    bool win = IsDown(0x5B) || IsDown(0x5C);

                    string? label = KeystrokeFormatter.Format(vk, ctrl, alt, shift, win);
                    if (!string.IsNullOrEmpty(label))
                    {
                        KeystrokeFormatted?.Invoke(label);
                    }
                }
            }
        }
        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
