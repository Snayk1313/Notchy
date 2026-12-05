#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>
/// Testing only (Debug builds, and only while the file "manter-notificacoes-teste" is in Notchy's folder): the
/// notifications' list is written down as it changes and read back when Notchy starts, so a test after a restart has
/// the same notifications. Without that file (and in every Release build) nothing here runs: the list is kept only
/// while Notchy runs, as always. Never the notification's content as the app sent it (its launch arguments).
/// </summary>
internal static class NoticeTestKeep
{
    private static string Flag => Path.Combine(AppSettings.Folder, "manter-notificacoes-teste");
    private static string FilePath => Path.Combine(AppSettings.Folder, "notificacoes-teste.json");
    public static bool On => !App.IsSnapshot && File.Exists(Flag);

    private sealed record Saved(uint Id, string App, string AppId, string Title, string Body, DateTime Time, bool IsPhoto, string? Picture, string? Accent, CalType? Calendar);
    private sealed record SavedAll(List<Saved> Notices, Dictionary<string, string> Pictures);

    private static System.Windows.Threading.DispatcherTimer? _soon;
    private sealed record Pic(string Key, string Data);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Pic> _pics = new();

    /// <summary>The kept notifications, oldest first (none when it's off).</summary>
    public static List<Notice> Load()
    {
        var list = new List<Notice>();
        if (!On || !SafeFile.TryRead(FilePath, out SavedAll? all) || all == null) return list;
        var pictures = new Dictionary<string, BitmapSource?>();
        foreach (var s in all.Notices.OrderBy(s => s.Time))
        {
            BitmapSource? picture = null;
            if (s.Picture != null && !pictures.TryGetValue(s.Picture, out picture) && all.Pictures.TryGetValue(s.Picture, out var b64))
                pictures[s.Picture] = picture = Decode(Convert.FromBase64String(b64));
            Color? accent = s.Accent != null ? (Color)ColorConverter.ConvertFromString(s.Accent) : null;
            list.Add(new Notice(s.Id, s.App, s.AppId, s.Title, s.Body, s.Time, picture, s.IsPhoto) { Accent = accent, CalendarType = s.Calendar });
        }
        return list;
    }

    /// <summary>Writes the list down a moment after it changed (several changes in a row: once).</summary>
    public static void SaveSoon(IReadOnlyList<Notice> history)
    {
        if (!On) return;
        if (_soon == null)
        {
            _soon = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _soon.Tick += (_, _) => { _soon.Stop(); Save((IReadOnlyList<Notice>)_soon.Tag!); };
        }
        _soon.Tag = history;
        _soon.Stop();
        _soon.Start();
    }

    private static void Save(IReadOnlyList<Notice> history)
    {
        try
        {
            var pictures = new Dictionary<string, string>();
            var saved = new List<Saved>();
            foreach (var n in history.Where(n => n.Local == null))
            {
                Pic? pic = null;
                if (n.Avatar != null && !_pics.TryGetValue(n.Avatar, out pic))
                {
                    // (each picture once: encoded the first time, the same one shared by many notifications)
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(n.Avatar));
                    using var ms = new MemoryStream();
                    enc.Save(ms);
                    var bytes = ms.ToArray();
                    _pics.AddOrUpdate(n.Avatar, pic = new Pic(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)), Convert.ToBase64String(bytes)));
                }
                if (pic != null) pictures[pic.Key] = pic.Data;
                saved.Add(new Saved(n.Id, n.App, n.AppId, n.Title, n.Body, n.Time, n.IsPhoto, pic?.Key, n.Accent?.ToString(), n.CalendarType));
            }
            SafeFile.Write(FilePath, System.Text.Json.JsonSerializer.Serialize(new SavedAll(saved, pictures)));
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
#endif
