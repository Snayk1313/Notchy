using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>
/// Notchy Notas' own icon (a fuchsia page with Notchy's eyes and a pencil with a red eraser), drawn here so it needs no
/// image file in the repo. Written once as a .ico beside the settings for "Abrir com"; the window shows it and gets its
/// own taskbar button (an app id of its own), apart from Notchy's Settings.
/// </summary>
internal static class NotesIcon
{
    public const string AppId = "Notchy.Notas";
    /// <summary>Bumped when the drawing changes, so the .ico is written again.</summary>
    private const int Version = 1;

    public static string File => Path.Combine(AppSettings.Folder, $"notas-{Version}.ico");

    private static Drawing Make()
    {
        var page = new LinearGradientBrush(Color.FromRgb(0xF7, 0xB4, 0xFF), Color.FromRgb(0xC9, 0x5B, 0xE0), new Point(0, 0), new Point(1, 1));
        var g = new DrawingGroup();
        void Add(Brush b, string path) => g.Children.Add(new GeometryDrawing(b, null, Geometry.Parse(path)));
        Add(page, "M12 4h24l11 11v33a4 4 0 0 1-4 4H12a4 4 0 0 1-4-4V8a4 4 0 0 1 4-4z");
        Add(new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255)), "M36 4v7a4 4 0 0 0 4 4h7z");
        var ink = new SolidColorBrush(Color.FromRgb(0x14, 0x0E, 0x1E));
        g.Children.Add(new GeometryDrawing(ink, null, new RectangleGeometry(new Rect(17, 24, 6, 13), 3, 3)));
        g.Children.Add(new GeometryDrawing(ink, null, new RectangleGeometry(new Rect(29, 24, 6, 13), 3, 3)));
        // the pencil, over the page's corner (turned 45°)
        var turn = new TransformGroup { Children = { new RotateTransform(45, 48, 46), new TranslateTransform(-2, -8) } };
        var pencil = new DrawingGroup { Transform = turn };
        pencil.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xFF, 0xD3, 0x6B)), null, new RectangleGeometry(new Rect(44, 30, 8, 24), 2, 2)));
        pencil.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xF3, 0xD9, 0xB1)), null, Geometry.Parse("M44 54h8l-4 7z")));
        pencil.Children.Add(new GeometryDrawing(ink, null, Geometry.Parse("M47 59.5h2l-1 1.8z")));
        pencil.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0xFF, 0x5A, 0x5A)), null, new RectangleGeometry(new Rect(44, 30, 8, 5), 2, 2)));
        g.Children.Add(pencil);
        g.Freeze();
        return g;
    }

    private static readonly Lazy<Drawing> Art = new(Make);

    public static BitmapSource Render(int size)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 64.0, size / 64.0));
            dc.DrawDrawing(Art.Value);
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>The .ico on disk (written the first time), or null if it can't be.</summary>
    public static string? EnsureFile()
    {
        try
        {
            if (System.IO.File.Exists(File)) return File;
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
            string tmp = File + ".tmp";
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
            System.IO.File.Move(tmp, File, true);
            return File;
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
