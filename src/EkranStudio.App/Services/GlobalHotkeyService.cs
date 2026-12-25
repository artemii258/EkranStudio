using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;

namespace EkranStudio.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Dictionary<int, HotkeyAction> _idToAction = new();
    private IntPtr _hwnd;
    private HwndSource? _source;
    private bool _paused;
    private HotkeyConfig _current = HotkeyConfig.CreateDefault();

    public Dictionary<HotkeyAction, bool> Statuses { get; } = new()
    {
        [HotkeyAction.ToggleRecording] = true,
        [HotkeyAction.TogglePause] = true,
        [HotkeyAction.SelectRegion] = true,
        [HotkeyAction.ToggleMic] = true,
    };

    public event Action<HotkeyAction>? HotkeyPressed;

    public void Attach(Window window)
    {
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
    }

    public Dictionary<HotkeyAction, bool> Apply(HotkeyConfig config)
    {
        _current = config.Clone();
        UnregisterAll();

        int nextId = 100;
        foreach (HotkeyAction action in Enum.GetValues<HotkeyAction>())
        {
            string raw = _current.Get(action);
            if (string.IsNullOrWhiteSpace(raw))
            {
                Statuses[action] = true;
                continue;
            }

            if (_paused)
            {
                Statuses[action] = true;
                continue;
            }

            var parsed = HotkeyUtils.Parse(raw);
            if (parsed is null || _hwnd == IntPtr.Zero)
            {
                Statuses[action] = false;
                continue;
            }

            int id = nextId++;
            bool ok = RegisterHotKey(_hwnd, id, parsed.Modifiers | HotkeyUtils.MOD_NOREPEAT, parsed.VirtualKey);
            Statuses[action] = ok;
            if (ok) _idToAction[id] = action;
        }

        return new Dictionary<HotkeyAction, bool>(Statuses);
    }

    public void Pause()
    {
        _paused = true;
        UnregisterAll();
    }

    public Dictionary<HotkeyAction, bool> Resume()
    {
        _paused = false;
        return Apply(_current);
    }

    private void UnregisterAll()
    {
        if (_hwnd != IntPtr.Zero)
        {
            foreach (int id in _idToAction.Keys)
            {
                UnregisterHotKey(_hwnd, id);
            }
        }
        _idToAction.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _idToAction.TryGetValue(wParam.ToInt32(), out var action))
        {
            handled = true;
            HotkeyPressed?.Invoke(action);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }
    }
}
