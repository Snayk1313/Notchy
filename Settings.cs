using System.Collections.Generic;
using System.Linq;
using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Notchy;

public enum IslandSize { Compact, Normal, Large }
public enum IslandStyle { Attached, Floating }
public enum IslandPlace { Top, Left, Right }
public enum OpenMode { Hover, Click }
/// <summary>A place rule's condition: the app in front, or filling the screen (maximized or full screen).</summary>
public enum PlaceWhen { Fullscreen, Front }

/// <summary>"Quando [app] estiver [em tela cheia], a ilha vai para a [direita]".</summary>
public sealed class PlaceRule
{
    public string Process { get; set; } = "";   // the process name ("zen", "chrome"): how it's recognised
    public string Name { get; set; } = "";      // the app's name, to show
    public PlaceWhen When { get; set; } = PlaceWhen.Fullscreen;
    public IslandPlace Place { get; set; } = IslandPlace.Right;
    public bool On { get; set; } = true;
}
public enum ClockMode { Auto, H12, H24 }
public enum AnimSpeed { Fast, Normal, Smooth }

public sealed class AppSettings
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notchy");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>Raised (on the UI thread) after any change made through the settings window.</summary>
    public static event Action? Changed;

    /// <summary>No settings file yet when Notchy started: a new install.</summary>
    public static bool WasFirstRun { get; private set; }

    public static AppSettings Current { get; private set; } = Load();

    // General
    public string Language { get; set; } = "pt";
    public AnimSpeed Speed { get; set; } = AnimSpeed.Normal;
    public bool GameMode { get; set; } = true;
    /// <summary>A timer or alarm ringing shows on the island even over a full-screen game or video.</summary>
    public bool RingFullscreen { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
    public int FocusMinutes { get; set; } = 30;
    public int BreakMinutes { get; set; } = 5;
    public string FocusTask { get; set; } = "";
    /// <summary>Relógio tab: the length of the next timer, and which page was last open (true = alarms).</summary>
    public int TimerMinutes { get; set; } = 10;
    /// <summary>3.0: how many times each length (minutes, as text) was started, for "Mais usados" in the Relógio.</summary>
    public Dictionary<string, int> TimerUsage { get; set; } = new();
    public bool ClockOnAlarms { get; set; }
    public string LastSeenNotes { get; set; } = ""; // the version whose news (WhatsNew.cs) were already shown
    public bool FocusQuiet { get; set; } = true;

    // Island
    public IslandSize Size { get; set; } = IslandSize.Normal;
    public IslandStyle Style { get; set; } = IslandStyle.Attached;
    /// <summary>Where the island normally sits: at the top, or standing on the left / right edge of the screen.</summary>
    public IslandPlace Place { get; set; } = IslandPlace.Top;
    /// <summary>Hold the island and drag it to the top or a side (it snaps into the spot near it).</summary>
    public bool PlaceDrag { get; set; } = true;
    /// <summary>Configurações → Posição: the island moves on its own while an app is in front or full screen.</summary>
    public List<PlaceRule> PlaceRules { get; set; } = new();
    public int SeeThrough { get; set; } = 0;        // 0..60 %
    public bool MusicColor { get; set; } = true;     // tint the expanded island with the album colour
    public OpenMode Open { get; set; } = OpenMode.Hover;
    public ClockMode Clock { get; set; } = ClockMode.Auto;
    public bool LyricsEnabled { get; set; } = true;
    public bool VolumeOsd { get; set; } = true;
    /// <summary>Hide Windows' own volume/brightness pop-up while Notchy shows its own (where Windows allows it).</summary>
    public bool HideWindowsOsd { get; set; } = true;
    /// <summary>Show Bluetooth earbuds/headphones connecting, their battery and low-battery warnings.</summary>
    public bool BudsAlerts { get; set; } = true;
    /// <summary>Weather location: automatic (Windows' location) or a city you picked (name + coordinates).</summary>
    public bool WeatherAuto { get; set; } = true;
    /// <summary>Other apps' notifications on the island; the apps you turned off; the apps seen so far (for the settings list).</summary>
    public bool NotifyEnabled { get; set; } = true;
    /// <summary>Windows stays quiet (no pop-up, no sound) and notifications show only on the island.</summary>
    public bool NotifyOnlyNotchy { get; set; }
    /// <summary>The notification card still appears when the island is hidden by a full-screen game or video.</summary>
    public bool NotifyFullscreen { get; set; }
    /// <summary>"Não perturbe": new notifications only go to the list (not shown on the island, no sound).</summary>
    public bool NotifyQuiet { get; set; }
    /// <summary>Brazil's national holidays on the calendar; the date's outline already blinked once to show it can be clicked.</summary>
    public bool CalendarHolidays { get; set; } = true;
    public bool CalendarHintSeen { get; set; }
    /// <summary>3.0: the home cards shown, in order (at most 4; empty = the first four).</summary>
    public List<string> HomeCards { get; set; } = new();
    /// <summary>3.0: the Dispositivos card as "bars" or "rings".</summary>
    public string DevCardStyle { get; set; } = "bars";
    /// <summary>3.0: the home widgets in order, with their size and variation (empty: made from HomeCards).</summary>
    public List<WidgetSpec> Widgets { get; set; } = new();
    public List<string> NotifyMuted { get; set; } = new();
    public List<string> NotifyApps { get; set; } = new();
    public string WeatherCity { get; set; } = "";
    public double WeatherLat { get; set; }
    public double WeatherLon { get; set; }
    public bool BlurEnabled { get; set; } = false;
    public int BlurIntensity { get; set; } = 60;     // 0..100
    public bool IslandShadow { get; set; } = true;
    public int GlowLevel { get; set; } = 1;          // 0 off, 1 subtle, 2 medium, 3 strong
    public int GradientStrength { get; set; } = 35; // coloured gradient behind the expanded tabs, 0..100
    public int BlurTint { get; set; } = 30;          // 0..100 darkening over the glass
    public bool EyesUseAlbumColor { get; set; } = true;
    public string EyeColor { get; set; } = "#FFFFFF";
    public bool LivelyEyes { get; set; } = true;
    /// <summary>The drop → light → waking eyes animation when Notchy opens.</summary>
    public bool IntroAnimation { get; set; } = true;
    public bool ShelfEnabled { get; set; } = true;
    /// <summary>Copiados: what you copy is kept (aba própria na ilha).</summary>
    public bool ClipEnabled { get; set; } = true;
    /// <summary>Notchy Notas: the pinned notes (full paths), in order; the files themselves are left alone.</summary>
    public List<string> NotesPinned { get; set; } = new();
    /// <summary>The home page's Notas widget: the note it shows ("" = the one called "Tarefas").</summary>
    public string NotesCard { get; set; } = "";
    /// <summary>Notchy Notas' tags, in order, each with its notes.</summary>
    public List<NoteTag> NotesTags { get; set; } = new();
    /// <summary>A note was renamed or moved: the home widget and its tag follow it; true when it had any of them.</summary>
    public bool NoteMoved(string from, string to)
    {
        bool Was(string p) => string.Equals(p, from, StringComparison.OrdinalIgnoreCase);
        bool card = Was(NotesCard);
        if (card) NotesCard = to;
        var tag = NotesTags.FirstOrDefault(t => t.Notes.Any(Was));
        if (tag != null) tag.Notes[tag.Notes.FindIndex(Was)] = to;
        return card || tag != null;
    }
    /// <summary>A note was deleted: its pin and its tag go too; true when it had any.</summary>
    public bool NoteGone(string path)
    {
        bool Was(string p) => string.Equals(p, path, StringComparison.OrdinalIgnoreCase);
        int had = NotesPinned.RemoveAll(Was);
        foreach (var t in NotesTags) had += t.Notes.RemoveAll(Was);
        return had > 0;
    }
    /// <summary>Notchy Notas: files opened from outside the notes folder, newest first (the window's "Arquivos recentes").</summary>
    public List<string> NotesRecent { get; set; } = new();
    /// <summary>The quick note's shortcut: a small card on the island, ready to type ("" = none).</summary>
    public string NotesQuickHotkey { get; set; } = "Win+Alt+Q";
    /// <summary>The Notchy Notas window: "left,top,width,height,maximized" (empty: centred, default size).</summary>
    public string NotesWindow { get; set; } = "";
    /// <summary>The Notchy Notas window's list put away (the text takes the whole window).</summary>
    public bool NotesSideAway { get; set; }
    /// <summary>The Notchy Notas window drawn bigger or smaller, all of it (1 = 100%).</summary>
    public double NotesScale { get; set; } = 1;
    /// <summary>Notchy Notas: misspelled words underlined (Windows' own speller).</summary>
    public bool NotesSpell { get; set; } = true;
    /// <summary>Notchy Notas: common typos fixed as you type ("voce" → "você").</summary>
    public bool NotesAutocorrect { get; set; } = true;
    /// <summary>Notchy Notas: a soft tap for every key typed in a note or its title, with its own volume.</summary>
    public bool NotesTyping { get; set; } = true;
    public int NotesTypingVolume { get; set; } = 40;  // 0..100
    /// <summary>The notes window already said, once, where the typing sound is turned down or off.</summary>
    public bool NotesTypingTold { get; set; }
    /// <summary>The size of the notes window's text when it opens (Ctrl+0 comes back to it) and whether a .txt starts with word wrap.</summary>
    public double NotesZoom { get; set; } = 1;
    public bool NotesWrap { get; set; } = true;
    /// <summary>Where the notes are kept ("" = Documentos\Notchy Notas).</summary>
    public string NotesFolder { get; set; } = "";
    public bool ClipPaused { get; set; }
    public int ClipMaxItems { get; set; } = 200;
    public int ClipMaxDays { get; set; } = 30;
    /// <summary>false: kept only while Notchy is open.</summary>
    public bool ClipSaveToDisk { get; set; } = true;
    /// <summary>The shortcut that opens Copiados from anywhere: WinAltV, CtrlAltV, CtrlShiftSpace or "" (none).</summary>
    public string ClipHotkey { get; set; } = "Win+Alt+V";
    /// <summary>Process names whose copies are never kept (password managers by default).</summary>
    public List<string> ClipIgnoredApps { get; set; } = new() { "1Password", "Bitwarden", "KeePass", "KeePassXC", "LastPass", "Dashlane", "Enpass", "NordPass", "ProtonPass", "RoboForm" };
    /// <summary>The screen capture's shortcut: "Snapshot" (the Print Screen key alone), a combination like "Ctrl+Shift+S", or "" (none).</summary>
    public string CaptureHotkey { get; set; } = "Snapshot";
    /// <summary>Where Salvar puts the captures ("" = Pictures\Notchy).</summary>
    public string CaptureFolder { get; set; } = "";
    public bool TransferProgress { get; set; } = true;
    public bool BatteryAlerts { get; set; } = true;
    public int BatteryLowPercent { get; set; } = 20;
    public bool ClaudePod { get; set; } = true;

    // Sounds
    public bool SoundsEnabled { get; set; } = true;
    public int SoundVolume { get; set; } = 45;       // 0..100
    public int AlarmVolume { get; set; } = 80;       // 0..100, the timer/alarm ring (its own, louder than the UI sounds)
    public bool SoundOpenClose { get; set; } = true;
    public bool SoundClicks { get; set; } = true;
    public bool SoundFocus { get; set; } = true;
    public bool SoundNotice { get; set; } = true;
    public bool ChatUseGemini { get; set; }

    // Claude Code
    public bool ClaudeEnabled { get; set; } = true;
    public bool ClaudeSoundDone { get; set; } = true;
    public bool ClaudeSoundAttention { get; set; } = true;
    public bool ClaudeAnswerOnIsland { get; set; } = true;
    public bool ClaudeWindowsNotifications { get; set; } = false;
    public bool ClaudeShowInCompact { get; set; } = true;
    public string ChatTranslateTo { get; set; } = "pt";  // Notchy Chat: pt / en / es

    // Spotify Web API (your own app's Client ID; the refresh token is DPAPI-encrypted)
    public string SpotifyClientId { get; set; } = "";
    public string SpotifyToken { get; set; } = "";

    public static AppSettings Load()
    {
        WasFirstRun = !File.Exists(FilePath);
        SafeFile.TryRead(FilePath, out AppSettings? s);
        return s ?? new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            SafeFile.Write(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            App.Log(ex); // (disk full, the file held by an antivirus...: the change stays in memory, at least it's on record)
        }
    }

    /// <summary>Save and notify everyone listening.</summary>
    public static void Commit()
    {
        Current.Save();
        Changed?.Invoke();
    }

    /// <summary>Settings brought from a backup (or the undo of one): saved, and everyone told.</summary>
    public static void Replace(AppSettings s)
    {
        Current = s;
        Commit();
    }

    public static void ResetAll()
    {
        Current = new AppSettings();
        Commit();
    }

    public double SpeedFactor => Speed switch { AnimSpeed.Fast => 0.7, AnimSpeed.Smooth => 1.3, _ => 1.0 };
    public double SizeScale => Size switch { IslandSize.Compact => 0.88, IslandSize.Large => 1.12, _ => 1.0 };
}

public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Notchy";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else
            key.DeleteValue(ValueName, false);
    }
}

/// <summary>Writes a file all at once: a crash or power cut mid-write leaves the old file intact, never half of one.</summary>
public static class SafeFile
{
    /// <summary>
    /// Reads a JSON file (none there: true, with nothing). One that can't be read — damaged, or from a version whose
    /// format changed — is copied aside as "name.bad-date" first, so starting empty never saves over the user's data; false then.
    /// </summary>
    public static bool TryRead<T>(string path, out T? value) where T : class
    {
        value = null;
        if (!File.Exists(path)) return true;
        try
        {
            value = JsonSerializer.Deserialize<T>(File.ReadAllText(path));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            App.Log(ex);
            try { File.Copy(path, $"{path}.bad-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }
    }

    public static void Write(string path, string text)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
