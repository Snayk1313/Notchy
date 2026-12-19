using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Notchy;

public enum TypeKey { Letter, Space, Enter, Back }

/// <summary>
/// Notchy Notas' typing sound: one soft tap for every key (space and Enter lower, the delete keys lighter), synthesized.
/// Opening an output for each sound (SoundService) is heard as a delay when typing, so this one keeps a small WASAPI stream
/// going while you type and stops it 8 s after the last key (a running stream would keep the PC from sleeping).
/// </summary>
public static class TypingSound
{
    private const int Rate = 48000, Takes = 6;
    private static readonly Lazy<float[][][]> Taps = new(() => Enum.GetValues<TypeKey>().Select(Render).ToArray());
    private static readonly List<(float[] Pcm, int At, float Gain)> Playing = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static readonly int[] LastTake = new int[4];
    private static Thread? _thread;
    private static long _lastKey;

    // ---------------------------------------------------------------- the keys

    /// <summary>The keys typed in <paramref name="box"/> sound (settings allowing), and the output gets ready when it takes the keyboard.</summary>
    public static void Attach(TextBoxBase box)
    {
        box.GotKeyboardFocus += (_, _) => { if (On && !box.IsReadOnly) Ready(); };
        box.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (On && !box.IsReadOnly && KindOf(e.Key, Keyboard.Modifiers) is { } kind)
            {
                Play(kind, e.IsRepeat);
                Typed?.Invoke(box);
            }
        }), handledEventsToo: true);
    }

    /// <summary>A key sounded in this box.</summary>
    public static event Action<TextBoxBase>? Typed;

    private static bool On => AppSettings.Current is { SoundsEnabled: true, NotesTyping: true, NotesTypingVolume: > 0 };

    /// <summary>The sound of a key; null for what doesn't write (arrows, shortcuts, F1...).</summary>
    internal static TypeKey? KindOf(Key key, ModifierKeys mods)
    {
        bool shortcut = (mods & ModifierKeys.Windows) != 0 || (mods & (ModifierKeys.Control | ModifierKeys.Alt)) is ModifierKeys.Control or ModifierKeys.Alt; // (both: AltGr, which writes)
        if (key is Key.Back or Key.Delete && mods is ModifierKeys.None or ModifierKeys.Shift or ModifierKeys.Control) return TypeKey.Back;
        if (shortcut) return null;
        return key switch
        {
            Key.Back or Key.Delete => TypeKey.Back,
            Key.Space => TypeKey.Space,
            Key.Enter => TypeKey.Enter,
            >= Key.D0 and <= Key.Z or >= Key.NumPad0 and <= Key.Divide or >= Key.Oem1 and <= Key.Oem102
                or Key.DeadCharProcessed or Key.ImeProcessed => TypeKey.Letter,
            _ => null,
        };
    }

    /// <summary>One tap, whatever the switches say (the settings' "listen" too).</summary>
    public static void Play(TypeKey kind, bool repeat = false)
    {
        long now = Stopwatch.GetTimestamp();
        double since = Stopwatch.GetElapsedTime(_lastKey, now).TotalMilliseconds;
        double volume = AppSettings.Current.NotesTypingVolume / 100.0;
        // a key held down is under half as loud; typing fast, a little quieter; and no two taps quite the same
        double gain = volume * volume * 1.6 * (repeat ? 0.45 : 1) * Math.Clamp(since / 160, 0.72, 1) * (0.93 + Random.Shared.NextDouble() * 0.14);
        int k = (int)kind, take = (LastTake[k] + 1 + Random.Shared.Next(Takes - 1)) % Takes;
        LastTake[k] = take;
#if DEBUG
        TestPlayed?.Invoke(kind, repeat);
        if (TestMuted) gain = 0;
#endif
        // (never waited for here: the first time, the taps are still being made by the sound's own thread)
        lock (Playing) Playing.Add((Taps.IsValueCreated ? Taps.Value[k][take] : Array.Empty<float>(), 0, (float)gain));
        Ready();
    }

    private static void Ready()
    {
        _lastKey = Stopwatch.GetTimestamp();
        if (_thread == null)
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Som ao digitar", Priority = ThreadPriority.Highest };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }
        Wake.Set();
    }

    // ---------------------------------------------------------------- the output

    private static void Run()
    {
        _ = Taps.Value;
        while (true)
        {
            Wake.WaitOne();
            while (Stopwatch.GetElapsedTime(_lastKey).TotalSeconds < 8)
            {
                try
                {
                    Stream();
                }
                catch (Exception ex)
                {
                    // (no output, or it went away: try again at the next key, not in a loop)
                    App.Log(ex);
                    lock (Playing) Playing.Clear();
                    break;
                }
            }
        }
    }

    /// <summary>Opens the output of the moment and feeds it until 8 s without a key, or until Windows' output changes.</summary>
    private static void Stream()
    {
        IAudioClient? client = null;
        IAudioRenderClient? render = null;
        using var more = new AutoResetEvent(false);
        try
        {
            client = (IAudioClient)AudioDevices.OpenDefault(typeof(IAudioClient).GUID, out string id);
            // mono floats; Windows converts to whatever the output is
            var format = new WaveFormat { Tag = 3, Channels = 1, Rate = Rate, BytesPerSecond = Rate * 4, Align = 4, Bits = 32 };
            Check(client.Initialize(0 /* shared */, unchecked((int)0x88040000) /* event, convert, good quality */, 0, 0, ref format, IntPtr.Zero));
            Check(client.SetEventHandle(more.SafeWaitHandle.DangerousGetHandle()));
            Check(client.GetBufferSize(out int size));
            var iid = typeof(IAudioRenderClient).GUID;
            Check(client.GetService(ref iid, out object service));
            render = (IAudioRenderClient)service;
            Feed(client, render, size);
            Check(client.Start());
#if DEBUG
            TestOpened?.Invoke();
#endif
            long look = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(_lastKey).TotalSeconds < 8)
            {
                if (!more.WaitOne(500)) throw new TimeoutException("Som ao digitar: a saída parou");
                Feed(client, render, size);
                if (Stopwatch.GetElapsedTime(look).TotalSeconds < 1) continue;
                look = Stopwatch.GetTimestamp();
                if (AudioDevices.DefaultId() != id) return; // (the headset came on: go on there)
            }
        }
        finally
        {
            client?.Stop();
            if (render != null) Marshal.ReleaseComObject(render);
            if (client != null) Marshal.ReleaseComObject(client);
        }
    }

    private static unsafe void Feed(IAudioClient client, IAudioRenderClient render, int size)
    {
        Check(client.GetCurrentPadding(out int waiting));
        int n = size - waiting;
        if (n <= 0) return;
        Check(render.GetBuffer(n, out IntPtr data));
        var mix = new Span<float>((void*)data, n);
        mix.Clear();
        lock (Playing)
            for (int i = Playing.Count - 1; i >= 0; i--)
            {
                var (pcm, at, gain) = Playing[i];
                int count = Math.Min(n, pcm.Length - at);
                for (int j = 0; j < count; j++) mix[j] += pcm[at + j] * gain;
                if (at + count >= pcm.Length) Playing.RemoveAt(i);
                else Playing[i] = (pcm, at + count, gain);
            }
        Check(render.ReleaseBuffer(n, 0));
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    // ---------------------------------------------------------------- the taps

    // [centre Hz, width, strength]: a keyboard's dry little tap has no note, only where its noise is
    private static readonly (double Freq, double Q, double Amp)[] Bands = { (2450, 2.6, 1.3), (1600, 2.4, 0.25), (780, 1.6, 0.3), (150, 1.2, 0.5) };

    private static float[][] Render(TypeKey kind)
    {
        var takes = Enumerable.Range(0, Takes).Select(v => Tap(kind, v)).ToArray();
        // space and Enter keep the letters' gain (lower, they come out softer); the delete keys, which repeat the most, a little under
        double gain = kind == TypeKey.Back ? 0.038 / Loudness(takes[0]) : 0.045 / Loudness(Tap(TypeKey.Letter, 0));
        foreach (var b in takes)
            for (int i = 0; i < b.Length; i++) b[i] *= (float)(gain * Math.Min(1, (b.Length - 1 - i) / (b.Length / 4.0)));
        return takes;
    }

    private static float[] Tap(TypeKey kind, int take)
    {
        var b = new float[(int)(0.09 * Rate)];
        bool back = kind == TypeKey.Back;
        double pitch = Math.Pow(2, (back ? -1.5 : -6) / 12.0) * (kind == TypeKey.Space ? 0.8 : kind == TypeKey.Enter ? 0.74 : 1);
        double fast = back ? 0.00168 : 0.0021, slow = back ? 0.0096 : 0.016, attack = 0.00078;
        for (int n = 0; n < Bands.Length; n++)
        {
            var (f, q, amp) = Bands[n];
            // the same grain in every tap (a new one each time would be heard as another tone), with a pinch that changes
            foreach (var (seed, mix) in new[] { (4001 + n * 17, 1.0), (9001 + n * 17 + take * 131, 0.06) })
            {
                Noise(b, f * pitch, q, amp * mix, fast, attack, seed);
                Noise(b, f * pitch, q, amp * mix * 0.1, slow, attack, seed + 5);
            }
        }
        // two gentle low-passes round off the top
        double c = Math.Exp(-2 * Math.PI * 3600 * pitch * Math.Pow(2, -0.48) / Rate), y = 0, z = 0;
        for (int i = 0; i < b.Length; i++)
        {
            y = (1 - c) * b[i] + c * y;
            z = (1 - c) * y + c * z;
            b[i] = (float)z;
        }
        return b;
    }

    /// <summary>Adds a burst of noise through a resonance (a band around <paramref name="freq"/>).</summary>
    private static void Noise(float[] b, double freq, double q, double amp, double decay, double attack, long seed)
    {
        double w = 2 * Math.PI * freq / Rate, al = Math.Sin(w) / (2 * q), a0 = 1 + al, x1 = 0, x2 = 0, y1 = 0, y2 = 0;
        for (int i = 0; i < b.Length; i++)
        {
            double t = (double)i / Rate;
            seed = seed * 16807 % 2147483647;
            double x = (seed / 2147483647.0 * 2 - 1) * Math.Min(1, t / attack) * Math.Exp(-t / decay);
            double y = (al * x - al * x2 + 2 * Math.Cos(w) * y1 - (1 - al) * y2) / a0;
            x2 = x1; x1 = x; y2 = y1; y1 = y;
            b[i] += (float)(y * amp);
        }
    }

    /// <summary>How loud the strongest 40 ms are to the ear (it hears little of the lows).</summary>
    internal static double Loudness(float[] b)
    {
        double low = 0, sum = 0, best = 0, a = Math.Exp(-2 * Math.PI * 450 / Rate);
        int w = (int)(0.04 * Rate);
        var e = new double[b.Length];
        for (int i = 0; i < b.Length; i++)
        {
            low = (1 - a) * b[i] + a * low;
            e[i] = Math.Pow(b[i] - low * 0.8, 2);
            sum += e[i] - (i >= w ? e[i - w] : 0);
            best = Math.Max(best, sum);
        }
        return Math.Sqrt(best / w);
    }

#if DEBUG
    internal static bool TestMuted;
    internal static Action? TestOpened;
    internal static Action<TypeKey, bool>? TestPlayed;
    internal static float[][] TestTaps(TypeKey kind) => Taps.Value[(int)kind];
    internal static int TestWaiting { get { lock (Playing) return Playing.Count; } }
#endif

    // ---------------------------------------------------------------- COM

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat { public short Tag, Channels; public int Rate, BytesPerSecond; public short Align, Bits, Extra; }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int flags, long duration, long period, ref WaveFormat format, IntPtr session);
        [PreserveSig] int GetBufferSize(out int frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out int frames);
        [PreserveSig] int IsFormatSupported(int shareMode, ref WaveFormat format, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long period, out long shortest);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(int frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(int frames, int flags);
    }
}
