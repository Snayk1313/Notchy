using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>
/// Notchy Notas' own icon (a fuchsia page with Notchy's eyes and two lines of writing, centred), drawn here so it needs no
/// image file in the repo. Written once as a .ico beside the settings for "Abrir com"; the window shows it and gets its
/// own taskbar button (an app id of its own), apart from Notchy's Settings.
/// </summary>
internal static class NotesIcon
{
    public const string AppId = "Notchy.Notas";
    /// <summary>Bumped when the drawing changes, so the .ico is written again.</summary>
    private const int Version = 3;

    public static string File => Path.Combine(AppSettings.Folder, $"notas-{Version}.ico");

    internal static readonly Color Ink = Color.FromRgb(0x14, 0x0E, 0x1E);
    private const double Grow = 58 / 48.0;
    /// <summary>The eyes in the 64-wide drawing, for who moves them.</summary>
    internal static Rect[] Eyes => new[] { 21.5, 33.5 }.Select(x => new Rect((x - 32) * Grow + 32, (25 - 32) * Grow + 32, 6 * Grow, 13 * Grow)).ToArray();

    private static Drawing Make(bool eyes)
    {
        var page = new LinearGradientBrush(Color.FromRgb(0xF7, 0xB4, 0xFF), Color.FromRgb(0xC9, 0x5B, 0xE0), new Point(0, 0), new Point(1, 1));
        var ink = new SolidColorBrush(Ink);
        var faint = new SolidColorBrush(Color.FromArgb(0x8C, 0x14, 0x0E, 0x1E));
        // the page is the middle of the square (no pencil off to a side pulling it off centre), 58 of the 64 tall
        var g = new DrawingGroup { Transform = new TransformGroup { Children = { new TranslateTransform(-32, -32), new ScaleTransform(Grow, Grow), new TranslateTransform(32, 32) } } };
        void Add(Brush b, Geometry geo) => g.Children.Add(new GeometryDrawing(b, null, geo));
        Add(page, Geometry.Parse("M16.5 8h24l11 11v33a4 4 0 0 1-4 4h-31a4 4 0 0 1-4-4V12a4 4 0 0 1 4-4z"));
        Add(new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255)), Geometry.Parse("M40.5 8v7a4 4 0 0 0 4 4h7z"));
        if (eyes) Add(ink, new RectangleGeometry(new Rect(21.5, 25, 6, 13), 3, 3));
        if (eyes) Add(ink, new RectangleGeometry(new Rect(33.5, 25, 6, 13), 3, 3));
        Add(faint, new RectangleGeometry(new Rect(21.5, 44, 18, 2.6), 1.3, 1.3));
        Add(faint, new RectangleGeometry(new Rect(21.5, 49, 11, 2.6), 1.3, 1.3));
        g.Freeze();
        return g;
    }

    private static readonly Lazy<Drawing> Art = new(() => Make(true));

    public static BitmapSource Render(int size, bool eyes = true)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 64.0, size / 64.0));
            dc.DrawDrawing(eyes ? Art.Value : Make(false));
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>The .ico on disk (written the first time), or null if it can't be.</summary>
    public static string? EnsureFile() => System.IO.File.Exists(File) ? File : Write(File);

    /// <summary>The icon in every size Windows asks for, as a .ico at <paramref name="path"/> (also the launcher's, NotchyNotas.ico).</summary>
    public static string? Write(string path)
    {
        try
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            var pngs = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(Render(sizes[i])));
                using var ms = new MemoryStream();
                enc.Save(ms);
                pngs[i] = ms.ToArray();
            }
            string tmp = path + ".tmp";
            using (var w = new BinaryWriter(System.IO.File.Create(tmp)))
            {
                w.Write((short)0);
                w.Write((short)1);
                w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((short)0);
                    w.Write((short)1);
                    w.Write((short)32);
                    w.Write(pngs[i].Length);
                    w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
            System.IO.File.Move(tmp, path, true);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            return null;
        }
    }

    /// <summary>The window: this icon, and a taskbar button of its own (not grouped with Notchy's Settings).</summary>
    public static void Apply(Window w, IntPtr hwnd)
    {
        w.Icon = Render(32);
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0) return;
            var key = new PropertyKey { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 }; // PKEY_AppUserModel_ID
            var value = new PropVariant { vt = 31 /* VT_LPWSTR */, ptr = Marshal.StringToCoTaskMemUni(AppId) };
            try { store.SetValue(ref key, ref value); store.Commit(); }
            finally { Marshal.FreeCoTaskMem(value.ptr); Marshal.ReleaseComObject(store); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { App.Log(ex); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr ptr; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
}
