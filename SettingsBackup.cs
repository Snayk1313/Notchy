using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Notchy;

/// <summary>
/// Configurações → Sobre → Backup: the choices saved to one file (".notchy", JSON) to take to another PC or keep for later,
/// in groups you tick; read back showing what would change, group by group, before applying, with an undo. Passwords,
/// keys and connected accounts (Spotify, calendars, Claude) never go in it, nor the history (Copiados, Prateleira,
/// notifications).
/// </summary>
public static class SettingsBackup
{
    public const string Extension = ".notchy";
    private const string AlarmsKey = "$alarms", NotesKey = "$notes";
    public const string NotesGroup = "notes";

    /// <summary>A group of options; <see cref="Props"/> are <see cref="AppSettings"/>' property names.</summary>
    public sealed record Group(string Key, bool OnByDefault, string[] Props);

    public static readonly Group[] Groups =
    {
        new("general", true, new[] { "Language", "GameMode", "Open", "Clock", "AutoUpdate", "RingFullscreen", "VolumeOsd", "HideWindowsOsd", "BudsAlerts", "BatteryAlerts", "BatteryLowPercent", "TransferProgress", "ShelfEnabled" }),
        new("look", true, new[] { "Size", "Style", "Speed", "SeeThrough", "MusicColor", "BlurEnabled", "BlurIntensity", "BlurTint", "IslandShadow", "GlowLevel", "GradientStrength", "EyesUseAlbumColor", "EyeColor", "LivelyEyes", "IntroAnimation" }),
        new("home", true, new[] { "HomeCards", "DevCardStyle", "Widgets" }),
        new("keys", true, new[] { "ClipHotkey", "CaptureHotkey", "NotesQuickHotkey", "NotesScale", "NotesZoom", "NotesWrap" }),
        new("clock", true, new[] { "FocusMinutes", "BreakMinutes", "FocusQuiet", "TimerMinutes", "TimerUsage", AlarmsKey }),
        new("notif", true, new[] { "NotifyEnabled", "NotifyOnlyNotchy", "NotifyFullscreen", "NotifyQuiet", "NotifyMuted", "NotifyApps" }),
        new("weather", true, new[] { "WeatherAuto", "WeatherCity", "WeatherLat", "WeatherLon", "CalendarHolidays" }),
        new("sounds", true, new[] { "SoundsEnabled", "SoundVolume", "AlarmVolume", "SoundOpenClose", "SoundClicks", "SoundFocus", "SoundNotice", "LyricsEnabled", "NotesTyping", "NotesTypingVolume" }),
        new("clip", true, new[] { "ClipEnabled", "ClipMaxItems", "ClipMaxDays", "ClipSaveToDisk", "ClipIgnoredApps" }),
        new("claude", true, new[] { "ClaudeEnabled", "ClaudeSoundDone", "ClaudeSoundAttention", "ClaudeAnswerOnIsland", "ClaudeWindowsNotifications", "ClaudeShowInCompact", "ClaudePod", "ChatTranslateTo", "ChatUseGemini" }),
        // (personal, in a file that may be passed on: off unless ticked)
        new(NotesGroup, false, new[] { NotesKey }),
        // (another PC may have other screens and folders: off unless ticked)
        new("place", false, new[] { "Place", "PlaceDrag", "PlaceRules" }),
        new("paths", false, new[] { "CaptureFolder", "NotesFolder" }),
    };

    /// <summary>The option's name as the settings window shows it (null: none to show).</summary>
    public static string? Label(string prop) => prop switch
    {
        AlarmsKey => Loc.T("bk.alarms"),
        _ when prop.StartsWith(NotesKey) => prop[NotesKey.Length..], // (a note's own name)
        "Size" => Loc.T("s.size"), "Style" => Loc.T("s.style"), "GlowLevel" => Loc.T("s.glow"), "EyeColor" => Loc.T("s.eyecolor"),
        "IntroAnimation" => Loc.T("s.intro"), "Open" => Loc.T("s.open"), "Speed" => Loc.T("s.speed"), "Language" => Loc.T("gen.language"),
        "BatteryLowPercent" => Loc.T("s.batlow"), "ClipHotkey" => Loc.T("s.cl.key"), "CaptureHotkey" => Loc.T("s.cap.key"), "NotesQuickHotkey" => Loc.T("s.no.quick"), "NotesScale" => Loc.T("s.no.scale"), "NotesZoom" => Loc.T("s.no.zoom"), "NotesWrap" => Loc.T("s.no.wrap"),
        "NotesTyping" => Loc.T("s.no.typing"), "NotesFolder" => Loc.T("s.no.folder"), "NotesTypingVolume" => Loc.T("s.no.typingvol"),
        "AlarmVolume" => Loc.T("s.so.alarm"), "AutoUpdate" => Loc.T("s.ab.auto"), "BatteryAlerts" => Loc.T("s.bat"), "BlurEnabled" => Loc.T("s.glass"),
        "BlurIntensity" => Loc.T("s.blur"), "BlurTint" => Loc.T("s.tint"), "BudsAlerts" => Loc.T("s.buds"), "CalendarHolidays" => Loc.T("s.calholidays"),
        "ClaudeAnswerOnIsland" => Loc.T("s.cl.answer"), "ClaudeEnabled" => Loc.T("s.cl.enabled"), "ClaudePod" => Loc.T("s.cl.pod"),
        "ClaudeShowInCompact" => Loc.T("s.cl.compact"), "ClaudeSoundAttention" => Loc.T("s.cl.att"), "ClaudeSoundDone" => Loc.T("s.cl.done"),
        "ClaudeWindowsNotifications" => Loc.T("s.cl.notify"), "ClipEnabled" => Loc.T("s.cl.on"), "ClipSaveToDisk" => Loc.T("s.cl.disk"),
        "EyesUseAlbumColor" => Loc.T("s.eyealbum"), "FocusQuiet" => Loc.T("s.fo.quiet"), "GameMode" => Loc.T("s.game"), "GradientStrength" => Loc.T("s.gradient"),
        "HideWindowsOsd" => Loc.T("s.hideosd"), "IslandShadow" => Loc.T("s.shadow"), "LivelyEyes" => Loc.T("s.lively"), "LyricsEnabled" => Loc.T("s.lyrics"),
        "MusicColor" => Loc.T("s.musiccolor"), "NotifyEnabled" => Loc.T("s.notif"), "NotifyFullscreen" => Loc.T("s.notif.full"),
        "NotifyOnlyNotchy" => Loc.T("s.notif.only"), "NotifyQuiet" => Loc.T("focus.quiet"), "PlaceDrag" => Loc.T("s.place.drag"), "RingFullscreen" => Loc.T("s.ck.full"),
        "SeeThrough" => Loc.T("s.see"), "ShelfEnabled" => Loc.T("s.fi.shelf"), "SoundClicks" => Loc.T("s.so.clicks"), "SoundFocus" => Loc.T("s.fo.sound"),
        "SoundNotice" => Loc.T("s.so.notice"), "SoundOpenClose" => Loc.T("s.so.openclose"), "SoundVolume" => Loc.T("s.so.volume"),
        "SoundsEnabled" => Loc.T("s.so.enabled"), "TransferProgress" => Loc.T("s.fi.xfer"), "VolumeOsd" => Loc.T("s.volume"),
        "HomeCards" or "Widgets" => Loc.T("bk.widgets"), "WeatherCity" => Loc.T("bk.city"), "Place" => Loc.T("bk.place"), "PlaceRules" => Loc.T("bk.rules"),
        "FocusMinutes" => Loc.T("bk.focusmin"), "CaptureFolder" => Loc.T("bk.capfolder"), "NotifyMuted" or "NotifyApps" => Loc.T("bk.apps"),
        _ => null
    };

    /// <summary>What's in a file that was read.</summary>
    public sealed class Loaded
    {
        public string Version = "", Pc = "", Name = "";
        public DateTime Made;
        public JsonObject Groups = new();
        public NotesBackup Notes = new();
    }

    /// <summary>The ticked groups' options (and the alarms, with Alarmes e foco), as the file's text.</summary>
    public static string Export(IEnumerable<string> keys, AppSettings s, IEnumerable<Alarm> alarms)
    {
        var all = (JsonObject)JsonSerializer.SerializeToNode(s)!;
        var groups = new JsonObject();
        foreach (var g in Groups.Where(g => keys.Contains(g.Key)))
        {
            var o = new JsonObject();
            foreach (var p in g.Props)
            {
                if (p == AlarmsKey) o[p] = JsonSerializer.SerializeToNode(alarms.ToList());
                else if (p == NotesKey) { if (NotesBackup.Pack(NotesStore.Folder) is { } notes) o[p] = notes; }
                else if (all[p] is { } v) o[p] = v.DeepClone();
            }
            if (o.Count > 0) groups[g.Key] = o;
        }
        var file = new JsonObject
        {
            ["notchy"] = WhatsNew.Version,
            ["made"] = DateTime.Now.ToString("o"),
            ["pc"] = Environment.MachineName,
            ["groups"] = groups
        };
        return file.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>A file exported before (null: not one, or damaged). Unknown groups and options are left out, so a file from
    /// another version still works.</summary>
    public static Loaded? Read(string path)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o || o["groups"] is not JsonObject groups) return null;
            var f = new Loaded { Name = Path.GetFileName(path), Version = (string?)o["notchy"] ?? "", Pc = (string?)o["pc"] ?? "" };
            DateTime.TryParse((string?)o["made"], null, System.Globalization.DateTimeStyles.RoundtripKind, out f.Made);
            foreach (var g in Groups)
                if (groups[g.Key] is JsonObject go)
                {
                    var keep = new JsonObject();
                    if (g.Key == NotesGroup)
                    {
                        f.Notes = NotesBackup.Parse(go[NotesKey]);
                        if (!f.Notes.Empty) f.Groups[g.Key] = keep;
                        continue;
                    }
                    foreach (var p in g.Props)
                        if (go[p] is { } v) keep[p] = v.DeepClone();
                    if (keep.Count > 0) f.Groups[g.Key] = keep;
                }
            return f.Groups.Count > 0 ? f : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>For each group in the file: the options that would change.</summary>
    public static List<(Group group, List<string> props)> Diff(Loaded f, AppSettings s, IEnumerable<Alarm> alarms)
    {
        var now = (JsonObject)JsonSerializer.SerializeToNode(s)!;
        now[AlarmsKey] = JsonSerializer.SerializeToNode(alarms.ToList());
        var list = new List<(Group, List<string>)>();
        foreach (var g in Groups)
        {
            if (f.Groups[g.Key] is not JsonObject go) continue;
            if (g.Key == NotesGroup)
            {
                list.Add((g, f.Notes.Coming(NotesStore.Folder).names.Select(n => NotesKey + n).ToList()));
                continue;
            }
            var changed = go.Where(kv => !JsonNode.DeepEquals(kv.Value, now[kv.Key])).Select(kv => kv.Key).ToList();
            list.Add((g, changed));
        }
        return list;
    }

    /// <summary>The settings with the ticked groups taken from the file (the notes apart: <see cref="Loaded.Notes"/>), and the file's alarms if those come too (else null).</summary>
    public static (AppSettings settings, List<Alarm>? alarms) Apply(Loaded f, IEnumerable<string> keys, AppSettings s)
    {
        var all = (JsonObject)JsonSerializer.SerializeToNode(s)!;
        List<Alarm>? alarms = null;
        foreach (var key in keys)
        {
            if (f.Groups[key] is not JsonObject go) continue;
            foreach (var (p, v) in go)
            {
                if (p == AlarmsKey) alarms = v?.Deserialize<List<Alarm>>();
                else all[p] = v?.DeepClone();
            }
        }
        return (all.Deserialize<AppSettings>() ?? s, alarms);
    }

    // ---- undo: what there was before the last import, kept on disk

    private static string UndoFile => Path.Combine(AppSettings.Folder, "before-import.json");

    public static void KeepForUndo(AppSettings s, IEnumerable<Alarm> alarms)
    {
        var o = new JsonObject { ["settings"] = JsonSerializer.SerializeToNode(s), ["alarms"] = JsonSerializer.SerializeToNode(alarms.ToList()) };
        Directory.CreateDirectory(AppSettings.Folder);
        SafeFile.Write(UndoFile, o.ToJsonString());
    }

    public static (AppSettings settings, List<Alarm> alarms)? ReadUndo()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(UndoFile)) is not JsonObject o) return null;
            var s = o["settings"]?.Deserialize<AppSettings>();
            var a = o["alarms"]?.Deserialize<List<Alarm>>() ?? new List<Alarm>();
            return s == null ? null : (s, a);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

#if DEBUG
    /// <summary>Self-check (NOTCHY_BACKUPTEST): export → change → read → diff → apply gives the exported values back; the
    /// accounts never go out; a group left unticked stays as it is. Nothing is saved.</summary>
    public static string SelfCheck()
    {
        var log = new System.Text.StringBuilder();
        void Check(bool ok, string what) => log.AppendLine((ok ? "ok   " : "FALHA ") + what);
        var a = new AppSettings { Size = IslandSize.Large, EyeColor = "#C4B0FF", SpotifyToken = "secret", SpotifyClientId = "id", Place = IslandPlace.Right, ClipHotkey = "Ctrl+Alt+V" };
        var alarms = new List<Alarm> { new() { Hour = 7, Minute = 30, Enabled = true } };
        string text = Export(Groups.Where(g => g.OnByDefault).Select(g => g.Key), a, alarms);
        Check(!text.Contains("secret") && !text.Contains("SpotifyClientId"), "a conta do Spotify não vai no arquivo");
        Check(!text.Contains("\"Place\""), "posição desmarcada não vai");
        string path = Path.Combine(Path.GetTempPath(), "notchy-selfcheck" + Extension);
        File.WriteAllText(path, text);
        var f = Read(path);
        File.Delete(path);
        Check(f != null && f.Groups.Count == Groups.Count(g => g.OnByDefault), "lê o arquivo de volta");
        var b = new AppSettings { SpotifyToken = "mine", Place = IslandPlace.Left };
        var diff = Diff(f!, b, new List<Alarm>());
        var look = diff.First(d => d.group.Key == "look").props;
        Check(look.Contains("Size") && look.Contains("EyeColor") && !look.Contains("GlowLevel"), $"diferenças da Aparência: {string.Join(", ", look)}");
        Check(diff.First(d => d.group.Key == "clock").props.Contains(AlarmsKey), "os alarmes contam como mudança");
        var (c, al) = Apply(f!, new[] { "look", "clock" }, b);
        Check(c.Size == IslandSize.Large && c.EyeColor == "#C4B0FF", "aplica a Aparência");
        Check(c.ClipHotkey == b.ClipHotkey, "Atalhos desmarcado no aplicar fica como estava");
        Check(c.SpotifyToken == "mine" && c.Place == IslandPlace.Left, "conta e posição ficam como estavam");
        Check(al != null && al.Count == 1 && al[0].Hour == 7 && al[0].Minute == 30, "traz os alarmes");
        File.WriteAllText(path, "{ \"groups\": { \"look\": { \"Size\": 2, \"Novidade\": true }, \"outro\": {} }, \"notchy\": \"9.9\" }");
        var future = Read(path);
        File.Delete(path);
        Check(future != null && future.Groups.Count == 1 && ((JsonObject)future.Groups["look"]!).Count == 1, "arquivo de versão futura: ignora o que não conhece");
        File.WriteAllText(path, "não é json");
        Check(Read(path) == null, "arquivo estragado: recusado");
        File.Delete(path);
        return log.ToString();
    }
#endif
}
