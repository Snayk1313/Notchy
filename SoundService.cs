using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Notchy;

public enum Sfx { Expand, Collapse, Click, Toggle, Done, Attention, FocusEnd, Like, Hello, Wave, Alarm, Notice }

/// <summary>
/// Soft, short UI sounds synthesized at startup (no third-party audio files).
/// Each one opens the output Windows uses at that moment, plays and closes it: nothing is kept open between sounds, so a
/// headset turned off and on, or the PC sleeping, can't leave them silent until Notchy restarts (WPF's MediaPlayer could).
/// </summary>
public static class SoundService
{
    private const int Rate = 48000; // (what Windows mixes at: no conversion on the way)
    private static readonly Lazy<Dictionary<Sfx, float[]>> Sounds = new(() => Enum.GetValues<Sfx>().ToDictionary(x => x, Render));
    private static readonly Dictionary<Sfx, DateTime> LastPlayed = new();

    /// <summary>Call once at startup so the first sound has no delay.</summary>
    public static void Warmup() => Task.Run(() => Sounds.Value);

    /// <summary>True while you focus with "Não perturbe" on: no notification or Claude sounds (UI sounds still play).</summary>
    public static bool Hushed { get; set; }

    public static void Play(Sfx sfx)
    {
        var st = AppSettings.Current;
        // a timer or alarm you set yourself always rings (it isn't a UI sound)
        if (sfx == Sfx.Alarm)
        {
            PlayNow(sfx);
            return;
        }
        if (!st.SoundsEnabled) return;
        // (focus hushes the alerts that come to you; your own clicks and the island opening still sound)
        if (Hushed && sfx is Sfx.Notice or Sfx.Done or Sfx.Attention) return;
        bool allowed = sfx switch
        {
            Sfx.Expand or Sfx.Collapse or Sfx.Hello or Sfx.Wave => st.SoundOpenClose,
            Sfx.Click or Sfx.Toggle or Sfx.Like => st.SoundClicks,
            Sfx.FocusEnd => st.SoundFocus,
            Sfx.Done => st.ClaudeSoundDone,
            Sfx.Attention => st.ClaudeSoundAttention,
            Sfx.Notice => st.SoundNotice,
            _ => true
        };
        if (allowed) PlayNow(sfx);
    }

    /// <summary>Plays regardless of per-event toggles (used by the "listen" buttons in settings).</summary>
    public static void Preview(Sfx sfx) => PlayNow(sfx);

    private static void PlayNow(Sfx sfx)
    {
        // Don't machine-gun the same sound.
        var now = DateTime.UtcNow;
        if (LastPlayed.TryGetValue(sfx, out var last) && (now - last).TotalMilliseconds < 60) return;
        LastPlayed[sfx] = now;

        double vol = (sfx == Sfx.Alarm ? AppSettings.Current.AlarmVolume : AppSettings.Current.SoundVolume) / 100.0;
        vol = Math.Clamp(vol * vol, 0, 1); // perceptual curve
        _ = Task.Run(() => OutputAsync(sfx.ToString(), WithLead(Sounds.Value[sfx], vol))); // (opening the output can take a while: never on the UI thread)
    }

    /// <summary>
    /// The sound at its volume, with silence first: Windows sometimes drops the first 10 ms of an output just opened (it began
    /// mid-wave, with a crackle). In floats, not 16 bits: at a low volume the rounding was a faint hiss.
    /// </summary>
    private static float[] WithLead(float[] sound, double volume)
    {
        int lead = Rate * 30 / 1000;
        var pcm = new float[lead + sound.Length + lead];
        for (int i = 0; i < sound.Length; i++) pcm[lead + i] = (float)(Math.Clamp(sound[i], -1f, 1f) * volume);
        return pcm;
    }

    /// <summary>Plays <paramref name="pcm"/> on the output of the moment; several can be playing at once.</summary>
    private static async Task OutputAsync(string name, float[] pcm)
    {
        IntPtr wave = IntPtr.Zero, data = IntPtr.Zero, header = IntPtr.Zero;
        try
        {
            var format = new WaveFormat { Tag = 3 /* float */, Channels = 1, Rate = Rate, BytesPerSecond = Rate * 4, Align = 4, Bits = 32 };
            int error = waveOutOpen(out wave, -1 /* the default output */, ref format, IntPtr.Zero, IntPtr.Zero, 0);
            if (error != 0)
            {
                wave = IntPtr.Zero;
                App.Log(new IOException($"waveOutOpen {name}: {error}"));
                return;
            }
            data = Marshal.AllocHGlobal(pcm.Length * 4);
            Marshal.Copy(pcm, 0, data, pcm.Length);
            int size = Marshal.SizeOf<WaveHeader>();
            header = Marshal.AllocHGlobal(size);
            Marshal.StructureToPtr(new WaveHeader { Data = data, Length = pcm.Length * 4 }, header, false);
            error = waveOutPrepareHeader(wave, header, size);
            if (error == 0) error = waveOutWrite(wave, header, size);
            if (error != 0)
            {
                App.Log(new IOException($"waveOutWrite {name}: {error}"));
                return;
            }
            // until it's done, or well past its end when the output went away meanwhile
            var limit = DateTime.UtcNow.AddSeconds(pcm.Length / (double)Rate + 2);
            while ((Marshal.PtrToStructure<WaveHeader>(header).Flags & 1 /* WHDR_DONE */) == 0 && DateTime.UtcNow < limit) await Task.Delay(50);
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
        finally
        {
            bool free = true;
            if (wave != IntPtr.Zero)
            {
                waveOutReset(wave);
                // (memory Windows still holds is left alone: a few KB lost, never a crash)
                if (header != IntPtr.Zero) free = waveOutUnprepareHeader(wave, header, Marshal.SizeOf<WaveHeader>()) == 0;
                waveOutClose(wave);
            }
            if (free)
            {
                Marshal.FreeHGlobal(header);
                Marshal.FreeHGlobal(data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat { public short Tag, Channels; public int Rate, BytesPerSecond; public short Align, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader { public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr wave, int device, ref WaveFormat format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr wave, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr wave, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr wave);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr wave, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr wave);

    // ------------------------------------------------------------------ synthesis

    private static float[] Render(Sfx s)
    {
        switch (s)
        {
            case Sfx.Expand: // soft rising two-note "bloop"
            {
                var b = Buffer(0.32);
                Tone(b, 0.000, 659.25, 0.20, 0.30, 0.10);
                Tone(b, 0.055, 987.77, 0.24, 0.26, 0.12);
                return b;
            }
            case Sfx.Collapse: // softer falling pair
            {
                var b = Buffer(0.30);
                Tone(b, 0.000, 880.00, 0.18, 0.22, 0.09);
                Tone(b, 0.050, 587.33, 0.22, 0.24, 0.11);
                return b;
            }
            case Sfx.Click: // tiny tick
            {
                var b = Buffer(0.05);
                Tone(b, 0, 2093.0, 0.035, 0.16, 0.012, harmonics: false);
                return b;
            }
            case Sfx.Toggle:
            {
                var b = Buffer(0.09);
                Tone(b, 0, 1318.5, 0.07, 0.16, 0.025, harmonics: false);
                return b;
            }
            case Sfx.Done: // gentle "ding-ding"
            {
                var b = Buffer(1.1);
                Tone(b, 0.00, 1046.5, 0.55, 0.26, 0.22, bell: true);
                Tone(b, 0.11, 1567.98, 0.90, 0.28, 0.32, bell: true);
                return b;
            }
            case Sfx.Attention: // two quick "pling"s
            {
                var b = Buffer(0.55);
                Tone(b, 0.00, 1396.9, 0.25, 0.24, 0.08, bell: true);
                Tone(b, 0.12, 1396.9, 0.35, 0.22, 0.10, bell: true);
                return b;
            }
            case Sfx.Like: // soft rising "pling-pling" for a liked song
            {
                var b = Buffer(0.6);
                Tone(b, 0.00, 1318.5, 0.30, 0.20, 0.10, bell: true);
                Tone(b, 0.07, 1975.5, 0.45, 0.20, 0.16, bell: true);
                return b;
            }
            case Sfx.Hello: // opening: a soft "bloop" as the drop becomes the island, then a quiet rising shimmer
            {
                var b = Buffer(1.0);
                Tone(b, 0.00, 392.00, 0.22, 0.22, 0.09);
                Tone(b, 0.05, 587.33, 0.26, 0.20, 0.11);
                Tone(b, 0.16, 1174.66, 0.55, 0.10, 0.22, bell: true);
                Tone(b, 0.24, 1567.98, 0.70, 0.09, 0.28, bell: true);
                return b;
            }
            case Sfx.Wave: // the opening "hi": a soft air swish on each swing of the little hand (0.18 s apart)
            {
                var b = Buffer(1.0);
                for (int k = 0; k < 5; k++)
                {
                    Swish(b, k * 0.18, 0.15, k % 2 == 0 ? 0.055 : 0.045);
                    Tone(b, k * 0.18 + 0.05, k % 2 == 0 ? 1760 : 1568, 0.08, 0.018, 0.03, harmonics: false);
                }
                return b;
            }
            case Sfx.Alarm: // a bright "ding-ding · ding-ding", repeated while the timer/alarm rings
            {
                var b = Buffer(1.3);
                for (int k = 0; k < 2; k++)
                {
                    double at = k * 0.42;
                    Tone(b, at, 1567.98, 0.30, 0.36, 0.10, bell: true);
                    Tone(b, at + 0.13, 2093.0, 0.45, 0.33, 0.14, bell: true);
                }
                return b;
            }
            case Sfx.Notice: // a notification from another app: one clear, glassy "ding"
                return Ding(1.0, 2093.0, 0.13, 2.0, 1.0, 0.03, 0.36, 0.74);
            case Sfx.FocusEnd: // three-note chime
            {
                var b = Buffer(1.6);
                Tone(b, 0.00, 1046.5, 0.9, 0.22, 0.30, bell: true);
                Tone(b, 0.18, 1318.5, 0.9, 0.22, 0.30, bell: true);
                Tone(b, 0.36, 1567.98, 1.2, 0.24, 0.40, bell: true);
                return b;
            }
        }
        return Buffer(0.01);
    }

    private static float[] Buffer(double seconds) => new float[(int)(seconds * Rate)];

    /// <summary>One FM strike (a glassy, electronic bell) with a very fast attack and a small room around it, normalized to <paramref name="peak"/>.</summary>
    private static float[] Ding(double seconds, double freq, double decay, double ratio, double index, double indexDecay, double room, double peak)
    {
        int n = (int)(seconds * Rate);
        double attack = 0.0015 * Rate;
        var dry = new double[n];
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / Rate;
            double mod = index * Math.Exp(-t / indexDecay) * Math.Sin(2 * Math.PI * freq * ratio * t);
            dry[i] = Math.Sin(2 * Math.PI * freq * t + mod) * Math.Min(1, i / attack) * Math.Exp(-t / decay);
        }

        // the room: four parallel echoes that fade at slightly different rates
        var wet = new double[n];
        foreach (var (delayMs, feedback) in new[] { (29.7, 0.62), (37.1, 0.58), (41.1, 0.55), (43.7, 0.52) })
        {
            int delay = (int)(delayMs / 1000 * Rate);
            var line = new double[n];
            for (int i = 0; i < n; i++)
            {
                line[i] = dry[i] + (i >= delay ? feedback * line[i - delay] : 0);
                wet[i] += line[i] / 4;
            }
        }

        double fade = 0.06 * Rate;
        var mixed = new double[n];
        double max = 0;
        for (int i = 0; i < n; i++)
        {
            mixed[i] = (dry[i] + room * wet[i]) * Math.Min(1, (n - 1 - i) / (double)(int)fade);
            max = Math.Max(max, Math.Abs(mixed[i]));
        }
        var result = new float[n];
        for (int i = 0; i < n; i++) result[i] = (float)(mixed[i] * peak / Math.Max(max, 1e-9));
        return result;
    }

    /// <summary>Adds a short band-passed noise "whoosh" that swells and fades (air moving).</summary>
    private static void Swish(float[] buf, double start, double length, double amp)
    {
        var rnd = new Random(7 + (int)(start * 1000));
        int s0 = (int)(start * Rate), n = (int)(length * Rate);
        double lo = 0, hi = 0;
        // one-pole filters: keep roughly 700 Hz - 4 kHz, the "fff" of a quick movement
        double aHi = Math.Exp(-2 * Math.PI * 4000 / Rate), aLo = Math.Exp(-2 * Math.PI * 700 / Rate);
        for (int i = 0; i < n && s0 + i < buf.Length; i++)
        {
            double x = rnd.NextDouble() * 2 - 1;
            hi = (1 - aHi) * x + aHi * hi;
            lo = (1 - aLo) * hi + aLo * lo;
            double band = hi - lo;
            double p = (double)i / n;
            double env = Math.Pow(Math.Sin(Math.PI * Math.Pow(p, 0.7)), 2);
            buf[s0 + i] += (float)(band * env * amp * 3);
        }
    }

    /// <summary>Adds a sine tone with soft attack and exponential decay.</summary>
    private static void Tone(float[] buf, double start, double freq, double length, double amp, double decay,
        bool harmonics = true, bool bell = false)
    {
        int s0 = (int)(start * Rate);
        int n = (int)(length * Rate);
        double attack = 0.006 * Rate;
        for (int i = 0; i < n && s0 + i < buf.Length; i++)
        {
            double t = (double)i / Rate;
            double env = Math.Min(1, i / attack) * Math.Exp(-t / decay);
            // the last third eases down to zero (a short fade from a note still sounding was heard as a tick)
            double tail = 0.5 - 0.5 * Math.Cos(Math.PI * Math.Min(1, (n - i) / (n / 3.0)));
            double w = 2 * Math.PI * freq * t;
            double v = Math.Sin(w);
            if (harmonics) v += 0.18 * Math.Sin(2 * w) * Math.Exp(-t / (decay * 0.6));
            if (bell) v += 0.22 * Math.Sin(2.76 * w) * Math.Exp(-t / (decay * 0.35)) + 0.08 * Math.Sin(5.4 * w) * Math.Exp(-t / (decay * 0.2));
            buf[s0 + i] += (float)(v * env * tail * amp);
        }
    }
}
