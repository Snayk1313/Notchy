using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Notchy;

/// <summary>
/// Battery of wireless headsets whose USB receiver doesn't tell Windows: Notchy asks the receiver itself over HID.
/// HyperX Cloud Alpha Wireless (03F0:098D): write <c>21 BB cmd</c>, the answer's byte 3 is the value
/// (03 = headset off? 1 = yes · 0C = charging? 1 = yes · 0B = battery %). Protocol facts from public notes
/// (HeadsetControl); the code is Notchy's own.
/// Rapoo 2.4 GHz mice: the receiver's vendor collection FF00:0002 pushes status report 7 every ~3 s; byte 8 (counting the
/// report id) is the battery.
/// </summary>
public static class HidBattery
{
    public sealed record Reading(string Name, int Percent, bool Charging);

    private const ushort HyperXVid = 0x03F0, CloudAlphaWirelessPid = 0x098D;
    private static string? _workingPath; // the receiver's interface that answered last time

    /// <summary>The HyperX headset's battery, or null when there's no receiver or the headset is off. Blocking (≈ up to a few seconds): call off the UI thread.</summary>
    public static Reading? ReadHyperX(Action<string>? log = null)
    {
        var paths = DevicePaths(HyperXVid, CloudAlphaWirelessPid);
        if (_workingPath != null && paths.Remove(_workingPath)) paths.Insert(0, _workingPath);
        foreach (var path in paths)
        {
            try
            {
                using var dev = Open(path, out int outLen, out int inLen, out _);
                if (dev == null) { log?.Invoke($"{path}: não abriu"); continue; }
                log?.Invoke($"{path}: saída={outLen} entrada={inLen}");
                if (outLen < 3 || inLen < 4) continue;
                var off = Ask(dev, outLen, inLen, 0x03, log);
                log?.Invoke($"  03 → {Hex(off)}");
                if (off == null) continue;
                _workingPath = path;
                if (off[3] == 1) return null; // (the receiver is in, the headset is off)
                var charging = Ask(dev, outLen, inLen, 0x0C, log);
                var level = Ask(dev, outLen, inLen, 0x0B, log);
                log?.Invoke($"  0C → {Hex(charging)}  0B → {Hex(level)}");
                if (level == null) return null;
                return new Reading("HyperX Cloud Alpha", Math.Clamp((int)level[3], 0, 100), charging?[3] == 1);
            }
            catch (Exception e)
            {
                log?.Invoke($"  erro: {e.GetType().Name}: {e.Message}");
            }
        }
        return null;
    }

    /// <summary>Sends <c>21 BB cmd</c> (padded to the output report) and waits up to 1 s for the matching answer.</summary>
    private static byte[]? Ask(FileStream dev, int outLen, int inLen, byte cmd, Action<string>? log = null)
    {
        var req = new byte[outLen];
        req[0] = 0x21;
        req[1] = 0xBB;
        req[2] = cmd;
        using var cts = new CancellationTokenSource(1000);
        try
        {
            dev.WriteAsync(req, 0, req.Length, cts.Token).GetAwaiter().GetResult();
            var buf = new byte[inLen];
            // other reports (volume keys, status pushes) may come first: wait for the one echoing the command
            for (int i = 0; i < 8; i++)
            {
                int n = dev.ReadAsync(buf, 0, buf.Length, cts.Token).GetAwaiter().GetResult();
                log?.Invoke($"    lido {cmd:X2}: {Hex(buf)}");
                if (n >= 4 && buf[0] == 0x21 && buf[1] == 0xBB && buf[2] == cmd) return buf;
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        return null;
    }

    private static Reading? _rapooLast;
    /// <summary>The last status report as it came (tests compare it with and without the charging cable).</summary>
    public static string? RapooRaw;
    private static DateTime _rapooAt;
    private static int _rapooWatching;

    /// <summary>
    /// A Rapoo mouse's battery: the receiver pushes it by itself (every few seconds while the mouse is on), so a
    /// background reader keeps the last one. Two layouts: report 07 (VT series, battery at byte 8) and report BB
    /// (7 bytes, battery at byte 6, e.g. 24AE:1227 "Rapoo Gaming Device"). Null when nothing came in the last 2 minutes.
    /// </summary>
    public static Reading? ReadRapoo()
    {
        if (Interlocked.Exchange(ref _rapooWatching, 1) == 0) Task.Run(WatchRapoo);
        return DateTime.UtcNow - _rapooAt < TimeSpan.FromMinutes(2) ? _rapooLast : null;
    }

    private static async Task WatchRapoo()
    {
        while (true)
        {
            var readers = new List<Task>();
            foreach (var path in DevicePaths(0x24AE, null))
            {
                var dev = Open(path, out _, out int inLen, out uint usage);
                if (dev == null || usage != 0xFF000002 || inLen < 7) { dev?.Dispose(); continue; }
                readers.Add(Task.Run(async () =>
                {
                    using (dev)
                    {
                        var buf = new byte[inLen];
                        try
                        {
                            while (true)
                            {
                                int n = await dev.ReadAsync(buf, 0, buf.Length);
                                RapooRaw = BitConverter.ToString(buf, 0, n);
                                int pct = n >= 9 && buf[0] == 0x07 ? buf[8] : n >= 7 && buf[0] == 0xBB ? buf[6] : -1;
                                // BB: byte 5 is the power state, 1 = on battery, 2 = charging, 0 = switching (its level is junk)
                                bool bb = buf[0] == 0xBB, charging = bb && buf[5] == 2;
                                if (pct is > 0 and <= 100 && !(bb && buf[5] == 0))
                                {
                                    _rapooLast = new Reading("Mouse Rapoo", pct, charging);
                                    _rapooAt = DateTime.UtcNow;
                                }
                            }
                        }
                        catch (Exception) { } // (unplugged: looked for again below)
                    }
                }));
            }
            if (readers.Count > 0) await Task.WhenAll(readers);
            await Task.Delay(TimeSpan.FromSeconds(30)); // (no receiver, or it was unplugged: look again in a while)
        }
    }

    private static string Hex(byte[]? b) => b == null ? "sem resposta" : BitConverter.ToString(b, 0, Math.Min(8, b.Length));

    // ------------------------------------------------------------------ Logitech (HID++ 2.0)
    //
    // Logitech's mice, keyboards and some headsets answer "HID++" questions: through their receiver (Unifying, Bolt,
    // Lightspeed: up to 6 devices, numbered 1–6) or straight (USB cable, Bluetooth: number 0xFF). A question is a long
    // report 11 [device] [feature's place] [function·our id] [arguments]; the "root" (place 0) tells where a feature sits.
    // Battery: feature 1004 (percentage, newer), 1000 (percentage, older) or 1001 (voltage, gaming mice). Name: 0005.
    // Protocol facts from public notes (Logitech's HID++ 2.0 documents, Solaar); the code is Notchy's own. Only questions
    // are sent, nothing that changes the device, and G HUB / Logi Options+ can stay open (each answer carries who asked).

    public sealed record Peripheral(string Name, int Percent, bool Charging, DeviceKind Kind);

    private const ushort LogiVid = 0x046D;
    private const byte LogiSoftwareId = 0x0B; // (ours: answers to G HUB's or Options+'s questions aren't taken for ours)
    private static readonly HashSet<ushort> LogiReceivers = new() { 0xC52B, 0xC532, 0xC548, 0xC539, 0xC53A, 0xC53D, 0xC53F, 0xC541, 0xC545, 0xC547, 0xC54D };

    private sealed class LogiDevice
    {
        public string Name = "Logitech";
        public DeviceKind Kind = DeviceKind.Other;
        public ushort Feature;     // 1004, 1000 or 1001
        public byte Place;         // where that feature sits on this device
    }

    // what was found on each receiver slot (null: nothing to read there), looked at again after a while
    private static readonly Dictionary<(string path, byte index), (LogiDevice? device, DateTime at)> _logi = new();

    /// <summary>The Logitech devices on now, with their battery. Blocking (a few seconds the first time): call off the UI thread.</summary>
    public static List<Peripheral> ReadLogitech()
    {
        var found = new List<Peripheral>();
        var log = new System.Text.StringBuilder();
        bool looked = false;
        foreach (var path in DevicePaths(LogiVid, null))
        {
            try
            {
                using var dev = Open(path, out int outLen, out int inLen, out uint usage);
                // the long-report collection (FF00:0002) is the one HID++ 2.0 talks on
                if (dev == null || usage != 0xFF000002 || outLen < 20 || inLen < 20) continue;
                bool receiver = System.Text.RegularExpressions.Regex.Match(path, @"pid_([0-9a-f]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m
                                && LogiReceivers.Contains(Convert.ToUInt16(m.Groups[1].Value, 16));
                log.AppendLine($"{path} (receptor: {receiver})");
                foreach (byte index in receiver ? new byte[] { 1, 2, 3, 4, 5, 6 } : new byte[] { 0xFF })
                {
                    var key = (path, index);
                    if (!_logi.TryGetValue(key, out var known) || known.device == null && DateTime.UtcNow - known.at > TimeSpan.FromMinutes(3))
                    {
                        looked = true;
                        known = (LogiDiscover(dev, inLen, index, log), DateTime.UtcNow);
                        _logi[key] = known;
                    }
                    if (known.device is not { } d) continue;
                    if (LogiBattery(dev, inLen, index, d, log) is { } b) found.Add(new Peripheral(d.Name, b.percent, b.charging, d.Kind));
                }
            }
            catch (Exception e)
            {
                log.AppendLine($"  erro: {e.GetType().Name}: {e.Message}");
            }
        }
        // (what was tried, for the first time someone runs it with a Logitech: %LOCALAPPDATA%\Notchy\logitech.log)
        if (looked && log.Length > 0)
            try { File.WriteAllText(Path.Combine(AppSettings.Folder, "logitech.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{log}"); } catch (IOException) { }
        return found;
    }

    /// <summary>What sits on a slot: its name, its kind and where its battery feature is (null: nothing, off, or no battery).</summary>
    private static LogiDevice? LogiDiscover(FileStream dev, int inLen, byte index, System.Text.StringBuilder log)
    {
        bool answered = false;
        byte? Place(ushort feature)
        {
            var r = Hpp(dev, inLen, index, 0x00, 0, (byte)(feature >> 8), (byte)feature);
            answered |= r != null;
            return r != null && r[4] != 0 ? r[4] : null;
        }
        var d = new LogiDevice();
        foreach (ushort f in new ushort[] { 0x1004, 0x1000, 0x1001 })
        {
            if (Place(f) is byte p) { d.Feature = f; d.Place = p; break; }
            if (!answered) break; // (an empty slot, or a device that's off: no point asking more)
        }
        if (d.Feature == 0)
        {
            log.AppendLine($"  {index:X2}: sem resposta ou sem bateria");
            return null;
        }
        if (Place(0x0005) is byte namePlace)
        {
            if (Hpp(dev, inLen, index, namePlace, 0) is { } count)
            {
                var name = new List<byte>();
                while (name.Count < count[4] && Hpp(dev, inLen, index, namePlace, 1, (byte)name.Count) is { } part)
                {
                    int take = Math.Min(16, count[4] - name.Count);
                    name.AddRange(part.AsSpan(4, take).ToArray());
                    if (take < 16) break;
                }
                string text = System.Text.Encoding.UTF8.GetString(name.ToArray()).TrimEnd('\0', ' ');
                if (text.Length > 0) d.Name = text;
            }
            if (Hpp(dev, inLen, index, namePlace, 2) is { } type) d.Kind = LogiKind(type[4]);
        }
        log.AppendLine($"  {index:X2}: {d.Name} ({d.Kind}), bateria pela {d.Feature:X4} na posição {d.Place}");
        return d;
    }

    private static (int percent, bool charging)? LogiBattery(FileStream dev, int inLen, byte index, LogiDevice d, System.Text.StringBuilder log)
    {
        var r = d.Feature switch
        {
            0x1004 => Hpp(dev, inLen, index, d.Place, 1), // get_status
            _ => Hpp(dev, inLen, index, d.Place, 0)       // GetBatteryLevelStatus / GetBatteryVoltage
        };
        if (r == null) return null; // (asleep or off)
        var result = LogiParse(d.Feature, r[4], r[5], r[6]);
        log.AppendLine($"  {index:X2}: {Hex(r)} → {result?.percent.ToString() ?? "?"}%{(result?.charging == true ? " carregando" : "")}");
        return result;
    }

    /// <summary>A battery answer's bytes (the three after the header) as a percentage and whether it's charging.</summary>
    internal static (int percent, bool charging)? LogiParse(ushort feature, byte a, byte b, byte c)
    {
        switch (feature)
        {
            case 0x1004:
            {
                // charge %, level (bits: 1 critical, 2 low, 4 good, 8 full), state (0 on battery, 1/2 charging, 3 full)
                int pct = a is > 0 and <= 100 ? a : (b & 8) != 0 ? 100 : (b & 4) != 0 ? 60 : (b & 2) != 0 ? 20 : (b & 1) != 0 ? 5 : -1;
                return pct < 0 ? null : (pct, c is 1 or 2 or 3);
            }
            case 0x1000:
                // level %, next level, state (0 on battery, 1 charging, 2 almost full, 3 full, 4 charging slowly)
                return a is > 0 and <= 100 ? (a, c is 1 or 2 or 3 or 4) : null;
            case 0x1001:
                // voltage in mV, then flags (bit 7: charging)
                return ((a << 8 | b) is int mv and > 2500 and < 5000) ? (LipoPercent(mv), (c & 0x80) != 0) : null;
        }
        return null;
    }

    /// <summary>A lithium cell's voltage as a percentage (the usual discharge curve, between its points in a straight line).</summary>
    internal static int LipoPercent(int mv)
    {
        (int mv, int pct)[] curve = { (4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60), (3811, 50), (3778, 40), (3751, 30), (3717, 20), (3671, 10), (3646, 5), (3579, 2), (3500, 0) };
        if (mv >= curve[0].mv) return 100;
        for (int i = 1; i < curve.Length; i++)
            if (mv >= curve[i].mv)
            {
                var (hiMv, hiPct) = curve[i - 1];
                var (loMv, loPct) = curve[i];
                return (int)Math.Round(loPct + (double)(mv - loMv) / (hiMv - loMv) * (hiPct - loPct));
            }
        return 0;
    }

    /// <summary>The kind from feature 0005's device type (0 keyboard, 3 mouse, 4 trackpad, 5 trackball, 8 headset).</summary>
    internal static DeviceKind LogiKind(byte type) => type switch { 0 or 2 => DeviceKind.Keyboard, 3 or 4 or 5 => DeviceKind.Mouse, 8 => DeviceKind.Headset, _ => DeviceKind.Other };

    /// <summary>One HID++ 2.0 question and its answer (null: an error, no answer in half a second, or the device gone).</summary>
    private static byte[]? Hpp(FileStream dev, int inLen, byte index, byte place, byte function, params byte[] args)
    {
        var req = new byte[20];
        req[0] = 0x11;
        req[1] = index;
        req[2] = place;
        req[3] = (byte)(function << 4 | LogiSoftwareId);
        args.CopyTo(req, 4);
        using var cts = new CancellationTokenSource(500);
        try
        {
            dev.WriteAsync(req, 0, req.Length, cts.Token).GetAwaiter().GetResult();
            var buf = new byte[inLen];
            // the device's own news (keys, battery changes) and answers to other programs may come first
            for (int i = 0; i < 24; i++)
            {
                int n = dev.ReadAsync(buf, 0, buf.Length, cts.Token).GetAwaiter().GetResult();
                if (n < 7 || buf[0] != 0x11 || buf[1] != index) continue;
                if (buf[2] == 0xFF && buf[3] == place && buf[4] == req[3]) return null; // (an error for our question)
                if (buf[2] == place && buf[3] == req[3]) return buf;
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        return null;
    }

    // ------------------------------------------------------------------ Win32 HID

    private static FileStream? Open(string path, out int outLen, out int inLen, out uint usage)
    {
        outLen = inLen = 0;
        usage = 0;
        var h = CreateFile(path, 0xC0000000 /* read | write */, 3 /* share read | write */, IntPtr.Zero, 3 /* open existing */, 0x40000000 /* overlapped */, IntPtr.Zero);
        if (h.IsInvalid) return null;
        if (HidD_GetPreparsedData(h, out var pp))
        {
            if (HidP_GetCaps(pp, out var caps) == 0x00110000) // HIDP_STATUS_SUCCESS
            {
                outLen = caps.OutputReportByteLength;
                usage = (uint)caps.UsagePage << 16 | caps.Usage;
                inLen = caps.InputReportByteLength;
            }
            HidD_FreePreparsedData(pp);
        }
        return new FileStream(h, FileAccess.ReadWrite, 0, true);
    }

    private static List<string> DevicePaths(ushort vid, ushort? pid)
    {
        var list = new List<string>();
        HidD_GetHidGuid(out var guid);
        var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12 /* present | device interface */);
        if (set == new IntPtr(-1)) return list;
        try
        {
            string want = pid is ushort p ? $"vid_{vid:x4}&pid_{p:x4}" : $"vid_{vid:x4}&";
            string wantBle = $"vid&02{vid:x4}" + (pid is ushort q ? $"_pid&{q:x4}" : ""); // (Bluetooth devices: "…_vid&02046d_pid&b023…")
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                var detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(detail + 4);
                    if (path != null && (path.Contains(want, StringComparison.OrdinalIgnoreCase) || path.Contains(wantBle, StringComparison.OrdinalIgnoreCase))) list.Add(path);
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices, NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr p, int flags);
    [DllImport("setupapi.dll")] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, uint i, ref SP_DEVICE_INTERFACE_DATA d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int need, IntPtr info);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr template);
}
