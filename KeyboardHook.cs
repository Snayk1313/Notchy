using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace Notchy;

/// <summary>
/// Sees every key before Windows does (a low-level keyboard hook): used to take Win + V from Windows, and to record a shortcut
/// (keys like Win + letter never reach a window). The hook has a thread of its own: Windows holds every key of every app
/// until the hook answers, so on the UI thread each busy moment of the island delayed all typing (100 ms to 1 s).
/// The handler runs on that thread (use the Dispatcher for anything of the UI) and must be quick; returning true swallows the key.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private delegate IntPtr Proc(int code, IntPtr wParam, IntPtr lParam);
    private readonly Proc _proc; // (kept alive while the hook exists)
    private IntPtr _hook;
    private uint _threadId;
    private readonly Func<int, bool, bool> _handler;

    /// <param name="handler">(virtual key, down) → swallow it?</param>
    public KeyboardHook(Func<int, bool, bool> handler)
    {
        _handler = handler;
        _proc = Callback;
        using var ready = new System.Threading.ManualResetEventSlim();
        new System.Threading.Thread(() =>
        {
            using (var module = Process.GetCurrentProcess().MainModule)
                _hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _proc, GetModuleHandle(module?.ModuleName), 0);
            _threadId = GetCurrentThreadId();
            IntPtr hook = _hook;
            ready.Set();
            if (hook == IntPtr.Zero) return;
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { } // (the hook is called from this loop)
            UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "Notchy keyboard hook" }.Start();
        ready.Wait();
    }

    public bool Active => _hook != IntPtr.Zero;
#if DEBUG
    internal static volatile int LastDelay = -1, LastDownTime;
#endif

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int message = wParam.ToInt32();
            int vk = Marshal.ReadInt32(lParam);
#if DEBUG
            LastDelay = Environment.TickCount - Marshal.ReadInt32(lParam, 12); // (KBDLLHOOKSTRUCT.time: when the key happened)
            if (message is 0x100 or 0x104) LastDownTime = Marshal.ReadInt32(lParam, 12);
#endif
            bool down = message is 0x100 or 0x104, up = message is 0x101 or 0x105;
            try
            {
                // (0xE8 is the key Notchy sends so letting go of Win doesn't open the Start menu: it passes through)
                if (vk != 0xE8 && (down || up) && _handler(vk, down)) return new IntPtr(1);
            }
            catch (Exception ex)
            {
                App.Log(ex);
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        PostThreadMessage(_threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero); // (its thread unhooks)
        _hook = IntPtr.Zero;
    }

    // ---------------------------------------------------------------- shortcuts as text: "Ctrl+Alt+V", "Win+V"

    public const uint ModAlt = 1, ModCtrl = 2, ModShift = 4, ModWin = 8;
    private static readonly (string name, uint mod)[] Mods = { ("Win", ModWin), ("Ctrl", ModCtrl), ("Alt", ModAlt), ("Shift", ModShift) };

    /// <summary>A modifier key (either side), or 0.</summary>
    public static uint ModOf(int vk) => vk switch
    {
        0x5B or 0x5C => ModWin,
        0x11 or 0xA2 or 0xA3 => ModCtrl,
        0x12 or 0xA4 or 0xA5 => ModAlt,
        0x10 or 0xA0 or 0xA1 => ModShift,
        _ => 0
    };

    /// <summary>The saved text of a shortcut (older versions saved "WinAltV" and the like).</summary>
    public static string Normalize(string name) => name switch
    {
        "WinAltV" => "Win+Alt+V",
        "CtrlAltV" => "Ctrl+Alt+V",
        "CtrlShiftSpace" => "Ctrl+Shift+Space",
        _ => name ?? ""
    };

    public static string Format(uint mods, int vk) =>
        string.Join("+", Mods.Where(m => (mods & m.mod) != 0).Select(m => m.name).Append(KeyInterop.KeyFromVirtualKey(vk).ToString()));

    public static (uint mods, uint vk)? Parse(string name)
    {
        var parts = Normalize(name).Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return null;
        uint mods = 0;
        foreach (var p in parts[..^1])
        {
            var m = Mods.FirstOrDefault(x => x.name.Equals(p, StringComparison.OrdinalIgnoreCase));
            if (m.mod == 0) return null;
            mods |= m.mod;
        }
        if (!Enum.TryParse<Key>(parts[^1], true, out var key)) return null;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        return vk == 0 ? null : (mods, (uint)vk);
    }

    /// <summary>A key that can be a shortcut on its own (nobody types with it): Print Screen, Pause, Scroll Lock, Insert, F1–F24.</summary>
    public static bool IsBareKey(int vk) => vk is 0x2C or 0x13 or 0x91 or 0x2D || vk is >= 0x70 and <= 0x87;

    /// <summary>A shortcut that is one key alone ("Snapshot" = Print Screen, "F9", "Pause"…), or null.</summary>
    public static int? ParseBare(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('+') || !Enum.TryParse<Key>(name, true, out var key)) return null;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        return IsBareKey(vk) ? vk : null;
    }

    public static string FormatBare(int vk) => vk == 0x2C ? "Snapshot" : KeyInterop.KeyFromVirtualKey(vk).ToString(); // (Print Screen has two names in Key: always this one)

    /// <summary>The keys as they are shown (one chip each).</summary>
    public static string[] Labels(string name)
    {
        if (ParseBare(name) is int bare) return new[] { KeyLabel(bare) };
        if (Parse(name) is not { } k) return Array.Empty<string>();
        var list = Mods.Where(m => (k.mods & m.mod) != 0).Select(m => m.name).ToList();
        list.Add(KeyLabel((int)k.vk));
        return list.ToArray();
    }

    public static string KeyLabel(int vk)
    {
        var key = KeyInterop.KeyFromVirtualKey(vk);
        return key switch
        {
            Key.Space => Loc.T("key.space"),
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (int)(key - Key.NumPad0),
            Key.Return => "Enter",
            Key.Snapshot => "Print Screen",
            Key.Scroll => "Scroll Lock",
            Key.Back => "Backspace",
            Key.Escape => "Esc",
            Key.Oem3 => "'",
            Key.OemMinus => "-",
            Key.OemPlus => "=",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            _ => key.ToString()
        };
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, Proc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; }
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
