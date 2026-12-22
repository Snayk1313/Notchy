using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// How smoothly the island animates, in %LOCALAPPDATA%\Notchy\perf.log: one line per burst of movement (open, close,
/// page turn...) with its frames, the usual gap between them, the worst one and how many missed the screen's refresh.
/// Above it, once per run: the graphics card, how WPF draws (GPU or CPU) and the window's size in pixels - so a machine
/// that stutters (an Intel Arc notebook) can be read from afar.
/// </summary>
public partial class MainWindow
{
    private readonly List<double> _perfGaps = new();
    private readonly List<double> _perfCode = new(); // time spent in OnFrame, per frame
    private bool _perfHeader;

    /// <summary>Drawn by the processor instead of the graphics card (only this window; switched at run time).</summary>
    public static bool CpuRender { get; private set; }

    private void PerfFrame(double gap)
    {
        if (gap > 0 && gap < 1000) _perfGaps.Add(gap);
        if (_perfGaps.Count >= 20000) PerfFlush(); // (busy for long - a Claude pod working: a line every couple of minutes)
    }

    private void PerfFlush()
    {
        var g = _perfGaps;
        if (g.Count < 20)
        {
            g.Clear();
            _perfCode.Clear();
            return;
        }
        // a visible hitch: WPF animates at 60 fps, so on a fast screen gaps of 2-3 refreshes are its normal pace
        double hitch = Math.Max(1000.0 / Math.Max(30, RefreshHz()) * 1.6, 25);
        int missed = g.Count(x => x > hitch);
        g.Sort();
        var c = _perfCode;
        c.Sort();
        string code = c.Count > 0 ? $"  código: mediana={c[c.Count / 2]:0.0}ms p95={c[(int)(c.Count * 0.95)]:0.0}ms pior={c[^1]:0.0}ms" : "";
        c.Clear();
        PerfWrite($"{DateTime.Now:HH:mm:ss} {(CpuRender ? "CPU" : "GPU")}  quadros={g.Count}  mediana={g[g.Count / 2]:0.0}ms  " +
                  $"p95={g[(int)(g.Count * 0.95)]:0.0}ms  pior={g[^1]:0.0}ms  travadas={missed} ({100.0 * missed / g.Count:0}%)" + code);
        g.Clear();
    }

#if DEBUG
    /// <summary>
    /// perf.log: any job of the window's queue that holds it over 100 ms (the island and the notes window stop meanwhile),
    /// by name; an async method's step shows the method. Debug only.
    /// </summary>
    private void WatchSlowJobs()
    {
        var started = new System.Collections.Generic.Dictionary<System.Windows.Threading.DispatcherOperation, long>();
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var methodField = typeof(System.Windows.Threading.DispatcherOperation).GetField("_method", flags);
        var argsField = typeof(System.Windows.Threading.DispatcherOperation).GetField("_args", flags);
        static string Name(object? o) => o switch
        {
            Delegate d when d.Target != null && d.Target.GetType().Name.Contains("StateMachineBox") => d.Target!.GetType().GenericTypeArguments.LastOrDefault()?.Name ?? d.Target.GetType().Name,
            Delegate d => $"{d.Method.DeclaringType?.Name}.{d.Method.Name}",
            null => "?",
            _ => o.GetType().Name,
        };
        Dispatcher.Hooks.OperationStarted += (_, e) => started[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
        Dispatcher.Hooks.OperationAborted += (_, e) => started.Remove(e.Operation);
        Dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out long t0)) return;
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            double ms = (t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms < 100) return;
            var m = methodField?.GetValue(e.Operation);
            var arg = argsField?.GetValue(e.Operation);
            string what = Name(m);
            // an await's continuation: the method it came back to
            if (m is System.Threading.SendOrPostCallback || what.Contains("Callback")) what += " → " + Name(arg);
            // a timer's tick: whose (the job itself only says "DispatcherTimer")
            if (arg is System.Windows.Threading.DispatcherTimer timer && typeof(System.Windows.Threading.DispatcherTimer).GetField("Tick", flags)?.GetValue(timer) is Delegate tick)
                what = $"relógio de {timer.Interval.TotalMilliseconds:0} ms → " + string.Join(", ", tick.GetInvocationList().Select(Name));
            PerfWrite($"{DateTime.Now:HH:mm:ss} UI PRESA {ms:0} ms [{e.Operation.Priority}]: {what}");
        };
    }
#endif

    internal void PerfWrite(string line)
    {
        try
        {
            string path = Path.Combine(AppSettings.Folder, "perf.log");
            if (!_perfHeader)
            {
                _perfHeader = true;
                var dpi = VisualTreeHelper.GetDpi(this);
                line = $"--- {DateTime.Now:yyyy-MM-dd HH:mm} Notchy {typeof(MainWindow).Assembly.GetName().Version}\n" +
                       $"GPU: {PrimaryGpu()}  |  WPF tier {RenderCapability.Tier >> 16}  |  tela {RefreshHz()} Hz, escala {dpi.DpiScaleX * 100:0}%\n" +
                       $"janela {Width * dpi.DpiScaleX:0}x{Height * dpi.DpiScaleY:0} px  |  tamanho {S.SizeScale:0.##}  |  sombra {S.IslandShadow}, desfoque {S.BlurEnabled}\n" + line;
            }
            if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024)
            {
                var keep = File.ReadAllLines(path);
                File.WriteAllLines(path, keep.Skip(keep.Length / 2));
            }
            File.AppendAllText(path, line + "\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Switches how the island is drawn: by the processor (some GPUs draw WPF's transparent windows slowly) or the GPU.</summary>
    public void SetCpuRender(bool on)
    {
        CpuRender = on;
        if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget is HwndTarget t) t.RenderMode = on ? RenderMode.SoftwareOnly : RenderMode.Default;
        PerfWrite($"{DateTime.Now:HH:mm:ss} --- agora desenhando pela {(on ? "CPU" : "GPU")}");
    }

    private static string PrimaryGpu()
    {
        var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref d, 0); i++, d.cb = Marshal.SizeOf<DISPLAY_DEVICE>())
            if ((d.StateFlags & 4) != 0) return d.DeviceString; // DISPLAY_DEVICE_PRIMARY_DEVICE
        return "?";
    }

    private static int RefreshHz()
    {
        var m = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        return EnumDisplaySettings(null, -1, ref m) && m.dmDisplayFrequency > 1 ? m.dmDisplayFrequency : 60; // -1: ENUM_CURRENT_SETTINGS
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE info, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
}
