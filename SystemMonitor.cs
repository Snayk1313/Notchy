using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Notchy;

/// <summary>One reading of the PC's load: CPU (and each thread), the GPU (use, temperature, its memory) and RAM.</summary>
public sealed record MonitorReading(double Cpu, double[] Cores, double Gpu, double? GpuTemp, double VramUsedGb, double RamPercent, double RamUsedGb);

/// <summary>
/// 3.0: the Monitor widget's numbers, read the way Task Manager reads them (performance counters, and the graphics
/// driver for the GPU's temperature), so nothing needs administrator. The CPU's temperature is left out on purpose:
/// Windows only gives it to programs running as administrator. Readings are taken only while someone looks.
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    private const double GiB = 1024d * 1024 * 1024;

    public string CpuName { get; } = "";
    public string GpuName { get; } = "";
    public double RamTotalGb { get; }
    public double VramTotalGb { get; }

    private readonly IntPtr _query;
    private readonly IntPtr _cpu, _cores, _gpu, _gpuMem;
    private uint _adapter; // the graphics driver's handle for the GPU whose temperature is read (0: none)
    private string? _luid; // the GPU in the counters' names ("luid_0x00000000_0x0000D1C3")
    private readonly object _gate = new();
    private DateTime _lastCollect;

    public SystemMonitor()
    {
        CpuName = Tidy(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string ?? "");
        (GpuName, VramTotalGb) = MainGpu();
        var m = new MEMORYSTATUSEX();
        if (GlobalMemoryStatusEx(m)) RamTotalGb = m.ullTotalPhys / GiB;
        if (PdhOpenQuery(null, IntPtr.Zero, out _query) == 0)
        {
            PdhAddEnglishCounter(_query, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out _cpu);
            PdhAddEnglishCounter(_query, @"\Processor Information(*)\% Processor Utility", IntPtr.Zero, out _cores);
            PdhAddEnglishCounter(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpu);
            PdhAddEnglishCounter(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _gpuMem);
            PdhCollectQueryData(_query); // (a rate needs two readings: this is the first)
            _lastCollect = DateTime.UtcNow;
        }
        OpenGpu();
    }

    /// <summary>A reading; null when the last one was too close (a rate over a few milliseconds reads wild).</summary>
    public MonitorReading? Sample()
    {
        lock (_gate)
        {
            if (_query != IntPtr.Zero) PdhCollectQueryData(_query);
            var now = DateTime.UtcNow;
            bool tooSoon = (now - _lastCollect).TotalMilliseconds < 400;
            _lastCollect = now;
            if (tooSoon) return null;
            double cpu = Pct(Value(_cpu));
            var cores = Items(_cores).Where(x => !x.name.Contains("_Total")).OrderBy(x => CoreOrder(x.name)).Select(x => Pct(x.v)).ToArray();
            var mem = Items(_gpuMem);
            // which GPU is the real one: the one using the most memory (a virtual display, like Parsec's, uses none)
            _luid ??= mem.OrderByDescending(x => x.v).Select(x => Luid(x.name)).FirstOrDefault(l => l != null);
            bool Mine(string name) => _luid == null || name.Contains(_luid, StringComparison.OrdinalIgnoreCase);
            // like Task Manager: the busiest kind of engine (3D, copy, video...), its processes added up
            double gpu = Pct(Items(_gpu).Where(x => Mine(x.name)).GroupBy(x => EngineKind(x.name)).Select(g => g.Sum(x => x.v)).DefaultIfEmpty(0).Max());
            double vram = mem.Where(x => Mine(x.name)).Select(x => x.v).DefaultIfEmpty(0).Max() / GiB;
            var m = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(m);
            double used = (m.ullTotalPhys - m.ullAvailPhys) / GiB;
            return new(cpu, cores, gpu, Temperature(_adapter), vram, m.ullTotalPhys > 0 ? used / (m.ullTotalPhys / GiB) * 100 : 0, used);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
            if (_adapter != 0) { var c = new D3DKMT_CLOSEADAPTER { hAdapter = _adapter }; D3DKMTCloseAdapter(ref c); _adapter = 0; }
        }
    }

    // ---- names

    /// <summary>"AMD Ryzen 9 5900X 12-Core Processor" → "AMD Ryzen 9 5900X"; "NVIDIA GeForce RTX 5070 Ti" stays.</summary>
    internal static string Tidy(string s)
    {
        s = Regex.Replace(s, @"\((R|TM|C)\)|®|™", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+\d+-Core Processor|\s+CPU\s*@.*$|\s+Processor$|\s+with Radeon.*$", "", RegexOptions.IgnoreCase);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    /// <summary>The name without the maker, for small places: "Ryzen 9 5900X", "RTX 5070 Ti".</summary>
    public static string Short(string name) => Regex.Replace(name, @"^(AMD|Intel|NVIDIA)\s+(GeForce\s+|Core\s+)?", "", RegexOptions.IgnoreCase).Trim();

    /// <summary>The display adapter with the most memory (a virtual one, like Parsec's, has none): its name and memory.</summary>
    private static (string, double) MainGpu()
    {
        string best = "";
        double bestGb = 0;
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in cls?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (!Regex.IsMatch(name, @"^\d{4}$")) continue;
                try
                {
                    using var k = cls!.OpenSubKey(name);
                    double gb = k?.GetValue("HardwareInformation.qwMemorySize") switch
                    {
                        long l => l / GiB,
                        byte[] { Length: >= 8 } b => BitConverter.ToInt64(b, 0) / GiB,
                        _ => k?.GetValue("HardwareInformation.MemorySize") switch { int i => (uint)i / GiB, byte[] { Length: >= 4 } b => BitConverter.ToUInt32(b, 0) / GiB, _ => 0 }
                    };
                    if (gb > bestGb && k?.GetValue("DriverDesc") is string desc) { bestGb = gb; best = Tidy(desc); }
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (System.Security.SecurityException) { }
        return (best, bestGb);
    }

    private static string? Luid(string name) => Regex.Match(name, @"luid_0x[0-9a-f]+_0x[0-9a-f]+", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value : null;
    internal static string EngineKind(string name) => (Luid(name) ?? "") + (name.LastIndexOf("engtype_", StringComparison.Ordinal) is int i and >= 0 ? name[(i + 8)..] : "");
    internal static int CoreOrder(string name) => name.Split(',') is [var g, var n] && int.TryParse(g, out int gi) && int.TryParse(n, out int ni) ? gi * 1000 + ni : int.MaxValue;
    private static double Pct(double v) => Math.Clamp(double.IsFinite(v) ? v : 0, 0, 100);

    // ---- the GPU's temperature: the graphics driver tells it (Windows 10 2004 and up, the same number Task Manager shows)

    private void OpenGpu()
    {
        var e = new D3DKMT_ENUMADAPTERS2();
        if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0) return;
        int size = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
        var buffer = Marshal.AllocHGlobal(size * (int)e.NumAdapters);
        try
        {
            e.pAdapters = buffer;
            if (D3DKMTEnumAdapters2(ref e) != 0) return;
            for (int i = 0; i < e.NumAdapters; i++)
            {
                var a = Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(buffer + i * size);
                if (_adapter == 0 && Temperature(a.hAdapter) is > 0)
                {
                    _adapter = a.hAdapter; // (its id here doesn't match the counters' one: those pick the GPU by its memory)
                    continue;
                }
                var c = new D3DKMT_CLOSEADAPTER { hAdapter = a.hAdapter };
                D3DKMTCloseAdapter(ref c);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static double? Temperature(uint adapter)
    {
        if (adapter == 0) return null;
        int size = Marshal.SizeOf<D3DKMT_ADAPTER_PERFDATA>();
        var data = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new D3DKMT_ADAPTER_PERFDATA(), data, false);
            var q = new D3DKMT_QUERYADAPTERINFO { hAdapter = adapter, Type = KMTQAITYPE_ADAPTERPERFDATA, pPrivateDriverData = data, PrivateDriverDataSize = (uint)size };
            if (D3DKMTQueryAdapterInfo(ref q) != 0) return null;
            double t = Marshal.PtrToStructure<D3DKMT_ADAPTER_PERFDATA>(data).Temperature / 10.0; // (in tenths of a degree)
            return t is > 0 and < 150 ? t : null;
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    // ---- performance counters (pdh.dll)

    private const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);

    private static double Value(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return 0;
        return PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var v) == 0 && v.CStatus == 0 ? v.doubleValue : 0;
    }

    private static List<(string name, double v)> Items(IntPtr counter)
    {
        var list = new List<(string, double)>();
        if (counter == IntPtr.Zero) return list;
        uint size = 0;
        if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out _, IntPtr.Zero) != PDH_MORE_DATA || size == 0) return list;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, buffer) != 0) return list;
            int item = IntPtr.Size + 16; // (the name, then the value: a status and the number, 8 apart)
            for (int i = 0; i < count; i++)
            {
                var p = buffer + i * item;
                uint status = (uint)Marshal.ReadInt32(p + IntPtr.Size);
                if (status != 0) continue; // (only confirmed numbers: one that just appeared reads wrong at first)
                list.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(p)) ?? "", BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p + IntPtr.Size + 8))));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double doubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")] private static extern int PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")] private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr items);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);

    // ---- memory

    [StructLayout(LayoutKind.Sequential)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        public uint dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);

    // ---- the graphics driver (gdi32.dll)

    private const int KMTQAITYPE_ADAPTERPERFDATA = 62;

    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] private struct D3DKMT_ADAPTERINFO { public uint hAdapter; public LUID AdapterLuid; public uint NumOfSources; public int bPrecisePresentRegionsPreferred; }
    [StructLayout(LayoutKind.Sequential)] private struct D3DKMT_ENUMADAPTERS2 { public uint NumAdapters; public IntPtr pAdapters; }
    [StructLayout(LayoutKind.Sequential)] private struct D3DKMT_QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pPrivateDriverData; public uint PrivateDriverDataSize; }
    [StructLayout(LayoutKind.Sequential)] private struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTER_PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
        public uint FanRPM, Power, Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 e);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO q);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER c);
}
