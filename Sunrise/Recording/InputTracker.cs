using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Sunrise.Model;
using Sunrise.Native;

namespace Sunrise.Recording;

/// <summary>
/// Global low-level mouse/keyboard hooks. Logs clicks, Ctrl+wheel zooms (and swallows them so the
/// app being recorded doesn't zoom too) and keystrokes (characters are NOT stored for plain typing).
/// </summary>
internal sealed class InputTracker : IDisposable
{
    public event Action? StopRequested;
    public event Action? PauseRequested;
    public event Action<double>? ZoomLevelChanged;

    readonly record struct Raw(long Ts, int Type, int A, int X, int Y, string? Label);
    const int TClickDown = 0, TClickUp = 1, TWheel = 2, TKey = 3;

    readonly ConcurrentQueue<Raw> _queue = new();
    readonly Win32.HookProc _mouseProc, _kbProc;   // fields keep the delegates alive while hooked
    readonly ZoomBuilder.LevelTracker _level = new();
    readonly ManualResetEventSlim _ready = new();
    IntPtr _mouseHook, _kbHook, _excludeHwnd;
    Thread? _thread;
    uint _threadId;
    int _originX, _originY;
    string? _lastShortcut;
    long _lastShortcutTs;

    readonly RecordingClock _clock;

    public InputTracker(RecordingClock clock)
    {
        _clock = clock;
        _mouseProc = MouseProc;
        _kbProc = KeyboardProc;
    }

    /// <param name="originX">Screen X of the captured monitor's top-left (events are stored relative to it).</param>
    public void Start(int originX, int originY)
    {
        _originX = originX;
        _originY = originY;
        _thread = new Thread(Run) { IsBackground = true, Name = "InputHooks" };
        _thread.Start();
        _ready.Wait(3000);
    }

    /// <summary>Clicks on this window (the recording toolbar) are ignored.</summary>
    public void SetExcludedWindow(IntPtr hwnd) => _excludeHwnd = hwnd;

    void Run()
    {
        _threadId = Win32.GetCurrentThreadId();
        var mod = Win32.GetModuleHandle(null);
        _mouseHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _mouseProc, mod, 0);
        _kbHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _kbProc, mod, 0);
        _ready.Set();
        while (Win32.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        if (_mouseHook != IntPtr.Zero) Win32.UnhookWindowsHookEx(_mouseHook);
        if (_kbHook != IntPtr.Zero) Win32.UnhookWindowsHookEx(_kbHook);
    }

    bool IsExcluded(Win32.POINT pt)
    {
        if (_excludeHwnd == IntPtr.Zero || !Win32.GetWindowRect(_excludeHwnd, out var r)) return false;
        return pt.X >= r.Left && pt.X < r.Right && pt.Y >= r.Top && pt.Y < r.Bottom;
    }

    IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            long ts = Stopwatch.GetTimestamp();
            var d = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
            int msg = (int)wParam;
            int x = d.pt.X - _originX, y = d.pt.Y - _originY;
            switch (msg)
            {
                case Win32.WM_LBUTTONDOWN: if (!IsExcluded(d.pt)) _queue.Enqueue(new(ts, TClickDown, 0, x, y, null)); break;
                case Win32.WM_LBUTTONUP: if (!IsExcluded(d.pt)) _queue.Enqueue(new(ts, TClickUp, 0, x, y, null)); break;
                case Win32.WM_RBUTTONDOWN: if (!IsExcluded(d.pt)) _queue.Enqueue(new(ts, TClickDown, 1, x, y, null)); break;
                case Win32.WM_RBUTTONUP: if (!IsExcluded(d.pt)) _queue.Enqueue(new(ts, TClickUp, 1, x, y, null)); break;
                case Win32.WM_MBUTTONDOWN: if (!IsExcluded(d.pt)) _queue.Enqueue(new(ts, TClickDown, 2, x, y, null)); break;
                case Win32.WM_MBUTTONUP: if (!IsExcluded(d.pt)) _queue.Enqueue(new(ts, TClickUp, 2, x, y, null)); break;
                case Win32.WM_MOUSEWHEEL:
                    // while paused Ctrl+wheel goes to the app as normal (nothing is recorded)
                    if (Win32.IsDown(Win32.VK_CONTROL) && !_clock.IsPaused)
                    {
                        int delta = (short)(d.mouseData >> 16);
                        _queue.Enqueue(new(ts, TWheel, delta, x, y, null));
                        if (_level.Apply(delta))
                        {
                            var lvl = _level.Level;
                            ThreadPool.QueueUserWorkItem(_ => ZoomLevelChanged?.Invoke(lvl));
                        }
                        return 1; // swallow: the recorded app must not zoom as well
                    }
                    break;
            }
        }
        return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && ((int)wParam == Win32.WM_KEYDOWN || (int)wParam == Win32.WM_SYSKEYDOWN))
        {
            long ts = Stopwatch.GetTimestamp();
            var k = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
            int vk = (int)k.vkCode;
            if (!IsModifier(vk))
            {
                bool ctrl = Win32.IsDown(Win32.VK_CONTROL), alt = Win32.IsDown(Win32.VK_MENU),
                     shift = Win32.IsDown(Win32.VK_SHIFT), win = Win32.IsDown(Win32.VK_LWIN) || Win32.IsDown(Win32.VK_RWIN);

                if (ctrl && shift && vk == 0x79) // Ctrl+Shift+F10 = stop recording
                {
                    ThreadPool.QueueUserWorkItem(_ => StopRequested?.Invoke());
                    return 1;
                }
                if (ctrl && shift && vk == 0x78) // Ctrl+Shift+F9 = pause / resume
                {
                    ThreadPool.QueueUserWorkItem(_ => PauseRequested?.Invoke());
                    return 1;
                }

                string name = KeyName(vk);
                if (ctrl || alt || win)
                {
                    var parts = new List<string>();
                    if (ctrl) parts.Add("Ctrl");
                    if (alt) parts.Add("Alt");
                    if (shift) parts.Add("Shift");
                    if (win) parts.Add("Win");
                    parts.Add(name);
                    var label = string.Join("+", parts);
                    // ignore key auto-repeat of the same shortcut
                    if (label != _lastShortcut || ts - _lastShortcutTs > Stopwatch.Frequency / 3)
                        _queue.Enqueue(new(ts, TKey, (int)KeyKind.Shortcut, 0, 0, label));
                    _lastShortcut = label;
                    _lastShortcutTs = ts;
                }
                else if (IsSpecial(vk))
                    _queue.Enqueue(new(ts, TKey, (int)KeyKind.Special, 0, 0, name));
                else
                    _queue.Enqueue(new(ts, TKey, (int)KeyKind.Plain, 0, 0, null));
            }
        }
        return Win32.CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5) or 0x5B or 0x5C or 0x14;

    static bool IsSpecial(int vk) => vk is 0x0D or 0x09 or 0x1B or 0x08 or 0x2E or (>= 0x21 and <= 0x28) or (>= 0x70 and <= 0x87);

    static string KeyName(int vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        >= 0x60 and <= 0x69 => "Num" + (vk - 0x60),
        0x0D => "Enter", 0x09 => "Tab", 0x1B => "Esc", 0x20 => "Space", 0x08 => "Backspace", 0x2E => "Delete",
        0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down",
        0x24 => "Home", 0x23 => "End", 0x21 => "PgUp", 0x22 => "PgDn", 0x2D => "Insert",
        0xBA => ";", 0xBB => "=", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "/", 0xC0 => "`",
        0xDB => "[", 0xDC => "\\", 0xDD => "]", 0xDE => "'",
        _ => "Key",
    };

    public void Stop()
    {
        if (_thread == null) return;
        Win32.PostThreadMessage(_threadId, Win32.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(2000);
        _thread = null;
    }

    /// <summary>Converts the raw queue into session events, in recording seconds from <paramref name="startTs"/>
    /// (paused time left out; events made while paused are dropped).</summary>
    public void Drain(long startTs, double duration, Session s)
    {
        double f = Stopwatch.Frequency;
        while (_queue.TryDequeue(out var r))
        {
            if (_clock.WasPaused(r.Ts)) continue;
            double t = _clock.Active(startTs, r.Ts) / f;
            if (t < 0 || t > duration) continue;
            switch (r.Type)
            {
                case TClickDown:
                case TClickUp:
                    s.Clicks.Add(new ClickEvent { T = t, X = r.X, Y = r.Y, B = (ClickButton)r.A, Up = r.Type == TClickUp });
                    break;
                case TWheel:
                    s.Wheels.Add(new WheelEvent { T = t, Delta = r.A, X = r.X, Y = r.Y });
                    break;
                case TKey:
                    s.Keys.Add(new KeyEvent { T = t, Kind = (KeyKind)r.A, Label = r.Label ?? "" });
                    break;
            }
        }
    }

    public void Dispose() => Stop();
}
