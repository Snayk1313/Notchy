using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Threading.Tasks;

namespace Notchy;

/// <summary>
/// Windows' own speller (spellcheck.h, the one Edge and WPF use), on a thread of its own: the notes' words are checked
/// there, so typing never waits for it. Only a plain check (which words are wrong); suggestions only when asked for, on a
/// right click (making them for every wrong word is what made WPF's speller hold the window 70-170 ms).
/// </summary>
internal static class Spelling
{
    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        object SupportedLanguages { get; }
        int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string tag);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string tag);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        [return: MarshalAs(UnmanagedType.LPWStr)] string get_LanguageTag();
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
        IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
        void Add([MarshalAs(UnmanagedType.LPWStr)] string word);
        void Ignore([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig] int Next(out ISpellingError? error);
    }

    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint get_StartIndex();
        uint get_Length();
    }

    private static readonly BlockingCollection<Action> Work = new();
    private static readonly Dictionary<string, ISpellChecker?> Checkers = new();
    private static ISpellCheckerFactory? _factory;
    private static bool _started;

    /// <summary>Bumped when a word is ignored or added: what was checked before may be wrong now.</summary>
    public static int Age;

    private static Task<T> Run<T>(Func<T> job)
    {
        lock (Work)
            if (!_started)
            {
                _started = true;
                new Thread(() => { foreach (var a in Work.GetConsumingEnumerable()) a(); }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Spelling" }.Start();
            }
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Work.Add(() =>
        {
            try { done.SetResult(job()); }
            catch (Exception ex) { App.Log(ex); done.SetException(ex); }
        });
        return done.Task;
    }

    /// <summary>The speller for that language (null: Windows has none). On the speller's thread only.</summary>
    private static ISpellChecker? For(string tag)
    {
        if (Checkers.TryGetValue(tag, out var c)) return c;
        try
        {
            _factory ??= (ISpellCheckerFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"))!)!;
            c = _factory.IsSupported(tag) != 0 ? _factory.CreateSpellChecker(tag) : null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { App.Log(ex); c = null; }
        return Checkers[tag] = c;
    }

    /// <summary>The wrong words (start, length) of each line.</summary>
    public static Task<List<(int At, int Length)>[]> Check(IReadOnlyList<string> lines, string tag) => Run(() =>
    {
        var all = new List<(int, int)>[lines.Count];
        var checker = For(tag);
        for (int i = 0; i < lines.Count; i++)
        {
            var found = all[i] = new();
            if (checker == null || string.IsNullOrWhiteSpace(lines[i])) continue;
            var errors = checker.Check(lines[i]);
            while (errors.Next(out var e) == 0 && e != null) found.Add(((int)e.get_StartIndex(), (int)e.get_Length()));
        }
        return all;
    });

    /// <summary>Up to <paramref name="most"/> words Windows thinks were meant (none if it takes too long).</summary>
    public static List<string> Suggest(string word, string tag, int most = 5)
    {
        var job = Run(() =>
        {
            var list = new List<string>();
            if (For(tag)?.Suggest(word) is not { } e) return list;
            var one = new string[1];
            while (list.Count < most && e.Next(1, one, IntPtr.Zero) == 0) list.Add(one[0]);
            return list;
        });
        try { return job.Wait(800) ? job.Result : new(); }
        catch (AggregateException) { return new(); }
    }

    /// <summary>Not marked any more while the app is open.</summary>
    public static Task Ignore(string word, string tag) => Run(() => { For(tag)?.Ignore(word); Age++; return 0; });

    /// <summary>Into Windows' user dictionary for the language: known from then on, here and in other apps.</summary>
    public static Task Add(string word, string tag) => Run(() => { For(tag)?.Add(word); Age++; return 0; });
}
