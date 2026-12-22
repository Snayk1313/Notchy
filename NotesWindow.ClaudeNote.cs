using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// A whole note made by Claude (the ✦ beside "Nova nota", or the hint in an empty note). What is asked and Claude's questions are in a sheet in the
/// note's place (NotesWindow.ClaudeSheet.cs); from the search on it's a note of the list, its file already there, and it's written in the note's own
/// editor, with its photos coming in (<see cref="NotePhotos"/>). Any other note can be opened meanwhile. One at a time.
/// </summary>
public sealed partial class NotesWindow
{
    private sealed class Job
    {
        public string Path = "", Asked = "", Title = "", Body = "", Prompt = "";
        public IChatRunner Runner = null!;
        public readonly CancellationTokenSource Stop = new();
        /// <summary>What it has looked up so far.</summary>
        public readonly List<string> Looks = new();
        /// <summary>The photos asked for, and those that are settled: their address in the note, or null when there's none.</summary>
        public readonly List<string> Wanted = new();
        public readonly Dictionary<string, string?> Photos = new(StringComparer.OrdinalIgnoreCase);
        public bool Writing, Ended, Fetching;
        /// <summary>How much of <see cref="Body"/> is on screen: it comes in lumps, it's shown at a steady pace.</summary>
        public int Shown;
        public double Carry;
        /// <summary>When all of it was on screen (its last words are still cooling).</summary>
        public long Rest;
        public string? Cut;
        public bool Settled => Ended && !Fetching && Wanted.TrueForAll(Photos.ContainsKey);
    }

    private Job? _job;
    private bool IsJob(string path) => _job != null && Same(path, _job.Path);
    /// <summary>The open note is the one Claude is making.</summary>
    private bool JobHere => _file != null && IsJob(_file.Path);

    // ---------------------------------------------------------------- from the request to the note

    private void StartJob()
    {
        string path;
        try { path = NotesStore.Create(Loc.T("notes.new")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            ShowAsk(Loc.F("notes.cantsave", Loc.T("notes.new")));
            return;
        }
        string answers = string.Join("\n", _quiz.Where(q => q.Picked.Count > 0).Select(q => $"- {q.Text} {string.Join(", ", q.Picked)}"));
        var job = _job = new Job { Path = path, Asked = _asked, Runner = NewRunner(), Prompt = _asked + (answers.Length > 0 ? $"\n\n{Loc.T("notes.new.p.answers")}\n{answers}" : "") };
        job.Runner.Research = true;
        job.Runner.Searching += q => { if (job == _job) { job.Looks.Add(q); if (JobHere) ShowLook(q); } };
        job.Runner.TextChanged += t => { if (job == _job) Take(job, t); };
        job.Runner.Finished += (t, error) =>
        {
            if (job != _job) return;
            if (!error) Take(job, t, all: true);
            if (job.Body.Trim().Length == 0) { DropJob(error ? t : Loc.T("notes.new.empty")); return; }
            if (error) job.Cut = t;
            job.Ended = true;
            CheckDone();
        };
        OpenFile(path);
        job.Runner.Run(job.Prompt, Loc.T("notes.new.p.note"), false, null);
    }

    /// <summary>What Claude wrote so far: the title, and the note under it. (What it may say before the title isn't the note.)</summary>
    private void Take(Job job, string text, bool all = false)
    {
        text = Clean(text);
        var head = Regex.Match(text, @"^#[ \t]+(.+)$", RegexOptions.Multiline);
        if (head.Success)
        {
            int end = head.Index + head.Length;
            if (!all && end >= text.Length) return; // (the title is still coming)
            (job.Title, job.Body) = (head.Groups[1].Value, text[end..].TrimStart('\n'));
        }
        else if (all) (job.Title, job.Body) = (job.Asked, text);
        else return;
        string title = NotesStore.CleanTitle(Regex.Replace(job.Title.Replace("**", ""), @"\s*[:|/]\s+", " - "));
        job.Title = Regex.Replace(title.Length > 70 ? title[..70] : title, @"\s+", " ").Trim();
        var lines = job.Body.Split('\n');
        foreach (string l in lines.Take(lines.Length - (all ? 0 : 1)))
            if (NotePhotos.AskedIn(l) is { } p && job.Wanted.Count < NotePhotos.Most && !job.Wanted.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) job.Wanted.Add(p.Name);
        FetchPhotos(job);
        if (job.Writing) return;
        job.Writing = true;
        RenderList();
        if (JobHere) StartWriting();
    }

    private async void FetchPhotos(Job job)
    {
        if (job.Fetching) return;
        job.Fetching = true;
        try
        {
            string folder = Path.GetDirectoryName(job.Path)!;
            while (job.Wanted.Where(n => !job.Photos.ContainsKey(n)).ToList() is { Count: > 0 } names)
            {
                var found = await NotePhotos.FindAsync(names, job.Stop.Token);
                foreach (string name in names)
                {
                    job.Photos[name] = found.TryGetValue(name, out var photo) ? await NotePhotos.KeepAsync(folder, name, photo, job.Stop.Token) : null;
                    job.Stop.Token.ThrowIfCancellationRequested();
                }
            }
        }
        catch (OperationCanceledException) { return; }
        finally { job.Fetching = false; }
        if (job == _job) CheckDone();
    }

    /// <summary>The note's lines as they stand; <paramref name="whole"/>: all of it, with no photo still to come.</summary>
    private static List<string> LinesOf(Job job, bool whole)
    {
        var list = new List<string>();
        bool ended = whole || job.Ended && job.Shown >= job.Body.Length;
        var rows = (whole ? job.Body : job.Body[..job.Shown]).Split('\n');
        for (int i = 0; i < rows.Length; i++)
        {
            string? l = rows[i].TrimEnd();
            if (i == rows.Length - 1 && !ended) l = Half(l);
            if (l != null) l = WithPhoto(l, job.Photos, whole ? null : job.Wanted);
            if (l == null || l.Length == 0 && (list.Count == 0 || list[^1].Length == 0 || list[^1].StartsWith('#'))) continue;
            list.Add(l);
        }
        while (whole && list.Count > 0 && list[^1].Length == 0) list.RemoveAt(list.Count - 1);
        return list;
    }

    /// <summary>A line with its photo; null: the line goes (no photo was found, or a picture from who knows where). One of <paramref name="coming"/> stays as its frame.</summary>
    private static string? WithPhoto(string line, Dictionary<string, string?> photos, List<string>? coming)
    {
        if (NotePhotos.AskedIn(line) is { } p)
            return photos.TryGetValue(p.Name, out var at) ? at == null ? null : NotePhotos.Line(p.Caption, at)
                : coming?.Contains(p.Name, StringComparer.OrdinalIgnoreCase) == true ? $"![{p.Caption}](foto:{p.Name})" : null;
        return Regex.IsMatch(line, @"^\s*!\[[^\]]*\]\([a-z]+:", RegexOptions.IgnoreCase) ? null : line;
    }

    /// <summary>The line being written, without the marks that aren't finished ("**bol", "- [", a photo's address); null: nothing to show yet.</summary>
    private static string? Half(string l)
    {
        if (l.EndsWith("**")) { if (Regex.Matches(l, @"\*\*").Count % 2 == 1) l = l[..^2].TrimEnd(); }
        else
        {
            if (l.EndsWith('*')) l = l[..^1].TrimEnd();
            if (Regex.Matches(l, @"\*\*").Count % 2 == 1) l += "**";
        }
        return Regex.IsMatch(l, @"^\s*(#{1,6}|\d+[.)]?|[-*+](\s+\[.?\]?)?|([-*+]\s+)?!.*)\s*$") ? null : l;
    }

    // ---------------------------------------------------------------- written before one's eyes

    private readonly TextBlock _pen = new() { Text = "✦", FontSize = 12, Foreground = Orange, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly RotateTransform _penTurn = new();
    private readonly TranslateTransform _penAt = new();
    private readonly ScaleTransform _penSize = new();
    /// <summary>The light that goes round the note while it's written.</summary>
    private Canvas? _edgeLight;
    private bool _writeTicks, _writeFollow;
    private TimeSpan _writeLast, _grewAt, _countedAt;

    /// <summary>The open note is being written: from what there is of it on.</summary>
    private void StartWriting(bool flies = true)
    {
        if (_job is not { } job || _editor is not { } ed) return;
        _title.Text = job.Title;
        if (flies && _stage == Stage.Search && _leaf is { } leaf)
        {
            // the little page goes up to where the note starts
            _stage = Stage.Leaving;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var (move, size) = (new TranslateTransform(), new ScaleTransform(1, 1));
            leaf.RenderTransformOrigin = new Point(0.5, 0.5);
            leaf.RenderTransform = new TransformGroup { Children = { size, move } };
            var span = TimeSpan.FromMilliseconds(340);
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }) size.BeginAnimation(p, new DoubleAnimation(0.2, span) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-_sheet.ActualWidth * 0.42, span) { EasingFunction = ease });
            leaf.BeginAnimation(OpacityProperty, NotesMotion.Later(1, 0, 160, 180));
            _sheetIn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(130)));
            var up = new DoubleAnimation(-_sheet.ActualHeight * 0.38, span) { EasingFunction = ease };
            up.Completed += (_, _) => { if (_stage == Stage.Leaving) { CloseSheet(); if (JobHere) StartWriting(flies: false); } };
            move.BeginAnimation(TranslateTransform.YProperty, up);
            return;
        }
        CloseSheet();
        ed.PreviewMouseWheel -= WriteTouched;
        ed.PreviewMouseWheel += WriteTouched;
        ed.PreviewMouseDown -= WriteTouched;
        ed.PreviewMouseDown += WriteTouched;
        _writeFollow = true;
        ed.Grow(LinesOf(job, false));
        ShowStop();
        job.Rest = 0;
        _pen.BeginAnimation(OpacityProperty, null);
        _penSize.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _penSize.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _pen.Visibility = Visibility.Visible;
        if (_edgeLight == null)
        {
            var light = _edgeLight = Sweep(out var round, 15, 0, lap: 3000);
            var over = (Grid)_stopBtn.Parent;
            over.Children.Insert(over.Children.IndexOf(_stopBtn), light);
            light.SizeChanged += (_, _) => round();
            light.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)));
        }
        _penTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1300)) { RepeatBehavior = RepeatBehavior.Forever });
        if (_writeTicks) return;
        _writeTicks = true;
        _writeLast = TimeSpan.Zero;
        CompositionTarget.Rendering += WriteFrame;
    }

    private void StopWriting()
    {
        if (_writeTicks) CompositionTarget.Rendering -= WriteFrame;
        _writeTicks = false;
        _pen.Visibility = Visibility.Collapsed;
        _penTurn.BeginAnimation(RotateTransform.AngleProperty, null);
        LightGoes();
    }

    private void LightGoes()
    {
        if (_edgeLight is not { } light) return;
        _edgeLight = null;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(300));
        fade.Completed += (_, _) =>
        {
            foreach (UIElement l in light.Children) l.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null);
            ((Panel)light.Parent).Children.Remove(light);
        };
        light.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>All written: the pen's star grows, turns and is gone.</summary>
    private void PenGoes()
    {
        var span = TimeSpan.FromMilliseconds(420);
        var grow = new DoubleAnimation(1, 2.2, span) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        _penSize.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        _penSize.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        _pen.BeginAnimation(OpacityProperty, new DoubleAnimation(_pen.Opacity, 0, span));
    }

    /// <summary>The little page comes up in the corner, hops among small stars and goes down again.</summary>
    private void Cheer()
    {
        const double Down = 176;
        var over = (Grid)_stopBtn.Parent;
        foreach (var old in over.Children.OfType<Grid>().Where(g => g.Tag is "cheer").ToList()) over.Children.Remove(old);
        var stars = new Canvas();
        for (int i = 0; i < 8; i++)
        {
            double a = i / 8.0 * 2 * Math.PI, far = i % 2 == 0 ? 76 : 92;
            var (at, size) = (new TranslateTransform(), new ScaleTransform(0, 0));
            var star = new TextBlock { Text = "✦", FontSize = 13, Foreground = i % 2 == 0 ? Orange : IdeaInk, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new TransformGroup { Children = { size, at } } };
            Canvas.SetLeft(star, 70);
            Canvas.SetTop(star, 62);
            at.BeginAnimation(TranslateTransform.XProperty, NotesMotion.Later(0, Math.Cos(a) * far, 620, 860));
            at.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(0, Math.Sin(a) * far, 620, 860));
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }) size.BeginAnimation(p, NotesMotion.Later(0.3, 1.1, 620, 860));
            star.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames { KeyFrames = { new DiscreteDoubleKeyFrame(0, TimeSpan.Zero), new DiscreteDoubleKeyFrame(1, TimeSpan.FromMilliseconds(860)), new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(1180)), new LinearDoubleKeyFrame(0, TimeSpan.FromMilliseconds(1560)) } });
            stars.Children.Add(star);
        }
        var leaf = new ClaudeLeaf { Happy = true };
        var up = new TranslateTransform(0, Down);
        var corner = new Grid { Tag = "cheer", Width = 152, Height = 146, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 34, 6), RenderTransform = up, Children = { stars, leaf } };
        over.Children.Insert(over.Children.IndexOf(_stopBtn), corner);
        var way = new DoubleAnimationUsingKeyFrames
        {
            KeyFrames =
            {
                new DiscreteDoubleKeyFrame(Down, TimeSpan.FromMilliseconds(200)), new EasingDoubleKeyFrame(0, TimeSpan.FromMilliseconds(800), NotesMotion.Spring),
                new DiscreteDoubleKeyFrame(0, TimeSpan.FromMilliseconds(2500)), new EasingDoubleKeyFrame(Down, TimeSpan.FromMilliseconds(2850), new CubicEase { EasingMode = EasingMode.EaseIn }),
            },
        };
        way.Completed += (_, _) => over.Children.Remove(corner);
        up.BeginAnimation(TranslateTransform.YProperty, way);
        var hop = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(840) };
        hop.Tick += (_, _) => { hop.Stop(); leaf.Hop(); };
        hop.Start();
    }

    private void WriteTouched(object sender, RoutedEventArgs e) => _writeFollow = false; // (you're reading: it doesn't pull you along)

    private void WriteFrame(object? sender, EventArgs e)
    {
        if (_job is not { Writing: true } job || !JobHere || _editor is not { } ed) { StopWriting(); return; }
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _writeLast) return;
        double dt = _writeLast == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _writeLast).TotalSeconds, 0, 0.1);
        _writeLast = now;
        int left = job.Body.Length - job.Shown;
        job.Carry += dt * Math.Max(140, left * 2.2);
        int step = Math.Min(left, (int)job.Carry);
        job.Carry -= (int)job.Carry;
        job.Shown += step;
        if ((now - _grewAt).TotalMilliseconds >= 33 || now < _grewAt) { _grewAt = now; ed.Grow(LinesOf(job, false)); }
        if (_writeFollow && ed.ScrollMost - ed.ScrollTop is > 0.5 and var far) ed.ScrollTop += far * (1 - Math.Exp(-dt / 0.12));
        var end = ed.GrowEnd;
        var host = (FrameworkElement)_pen.Parent;
        var at = end.IsEmpty ? new Point(0, -99) : ed.TranslatePoint(new Point(end.Right, end.Top + end.Height / 2), host);
        (_penAt.X, _penAt.Y) = (at.X + 5, at.Y - _pen.ActualHeight / 2);
        _pen.Opacity = at.Y < 4 || at.Y > host.ActualHeight - 4 ? 0 : 1;
        if ((now - _countedAt).TotalMilliseconds >= 400 || now < _countedAt) { _countedAt = now; UpdateCounts(); }
        CheckDone();
    }

    // ---------------------------------------------------------------- done, stopped

    private void CheckDone()
    {
        if (_job is not { Settled: true } job) return;
        if (!JobHere) { FinishJob(job); return; }
        if (job.Shown < job.Body.Length || !_writeTicks) return;
        long now = Environment.TickCount64;
        if (job.Rest == 0)
        {
            job.Rest = now;
            PenGoes();
            LightGoes();
        }
        else if (now - job.Rest >= NoteEditor.WarmMs) FinishJob(job, cheers: job.Cut == null);
    }

    private void FinishJob(Job job, bool cheers = false)
    {
        bool here = JobHere;
        string text = string.Join("\n", LinesOf(job, true));
        _job = null;
        job.Stop.Cancel();
        job.Runner.Cancel();
        StopWriting();
        ShowStop();
        if (!here) { KeepAway(job, text); return; }
        CloseSheet();
        var ed = _editor!;
        ed.PreviewMouseWheel -= WriteTouched;
        ed.PreviewMouseDown -= WriteTouched;
        ed.Grow(Array.Empty<string>().Concat(text.Split('\n')).ToList());
        ed.GrowDone(text);
        _dirty = true;
        Write();
        _title.Text = job.Title;
        RenameNote();
        ShowTools();
        UpdateMeta();
        UpdateCounts();
        ShowHint();
        NotesMotion.Glow(_sel, ClaudeOrange);
        if (job.Cut != null) ShowBar(Loc.F("notes.new.cut", job.Cut));
        else if (_writeFollow) ToTop(ed);
        if (cheers) Cheer();
    }

    /// <summary>It got done with another note open: written in its file, its row lights up.</summary>
    private void KeepAway(Job job, string text)
    {
        string path = job.Path;
        try
        {
            var f = File.Exists(path) ? NoteFile.Load(path) : NoteFile.Empty(path);
            if (f.Text.Trim().Length > 0) path = f.SaveAs(NotesStore.FreeName(Path.GetDirectoryName(path)!, job.Title, ".md"), text).Path; // (someone wrote in it meanwhile: theirs stays)
            else
            {
                f.Save(text);
                NoteHasMoved(job.Path, path = f.Rename(job.Title));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            NoteDrafts.Write(path, text); // (put back when that note opens)
            ShowBar(Loc.F("notes.cantsave", job.Title));
        }
        RenderList();
        if (_list.Children.OfType<Border>().FirstOrDefault(r => r.Tag is string p && Same(p, path)) is not { } row) return;
        var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = ClaudeOrange, BlurRadius = 22, ShadowDepth = 0, Opacity = 0 };
        row.Effect = glow;
        var shine = new DoubleAnimationUsingKeyFrames { KeyFrames = { new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260))), new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300))) } };
        shine.Completed += (_, _) => { if (row.Effect == glow) row.Effect = null; };
        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, shine);
    }

    /// <summary>"Parar": while it searches, back to the request; while it writes, what's on screen stays.</summary>
    private void StopJob()
    {
        if (_job is not { } job) return;
        if (!job.Writing || LinesOf(job, false).Count == 0) { DropJob(null); return; }
        job.Body = job.Body[..job.Shown];
        if (Half(job.Body.Split('\n')[^1]) is { } last) job.Body = job.Body[..(job.Body.LastIndexOf('\n') + 1)] + last;
        FinishJob(job);
    }

    /// <summary>Nothing came of it: its empty file goes, the request comes back (with what went wrong).</summary>
    private void DropJob(string? problem, bool ask = true)
    {
        if (_job is not { } job) return;
        bool here = JobHere;
        _job = null;
        job.Stop.Cancel();
        job.Runner.Cancel();
        StopWriting();
        ShowStop();
        _created = job.Path; // (as an empty "Nova nota": removed when another note opens)
        if (!here) { DropEmptyCreated(null); RenderList(); if (problem != null) ShowBar(problem); return; }
        if (_editor is { } ed) ed.ReadOnly = false;
        ShowTools();
        RenderList();
        if (ask) { _asked = job.Asked; ShowAsk(problem); }
    }

    /// <summary>The window closes or the app ends: what was written is kept, with the photos that came.</summary>
    private void EndJob()
    {
        CloseSheet();
        if (_job is not { } job) return;
        if (job.Body.Trim().Length == 0) { DropJob(null, ask: false); return; }
        job.Shown = job.Body.Length;
        FinishJob(job);
    }

    private void ToTop(NoteEditor ed)
    {
        double from = ed.ScrollTop;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Frame(object? s, EventArgs e)
        {
            double t = Math.Min(1, clock.ElapsedMilliseconds / 650.0);
            if (ed != _editor || Mouse.LeftButton == MouseButtonState.Pressed) t = 2;
            else ed.ScrollTop = from * Math.Pow(1 - t, 3);
            if (t >= 1) CompositionTarget.Rendering -= Frame;
        }
        CompositionTarget.Rendering += Frame;
        ed.PreviewMouseWheel += Stop;
        void Stop(object s, MouseWheelEventArgs e) { ed.PreviewMouseWheel -= Stop; CompositionTarget.Rendering -= Frame; }
    }

    /// <summary>A note was opened: Claude's goes on where it is (the sheet, or its lines so far); any other puts the sheet away.</summary>
    private void ShowJob(bool same)
    {
        if (JobHere)
        {
            var job = _job!;
            if (!job.Writing) ShowSearch();
            else
            {
                job.Shown = job.Body.Length;
                StartWriting(flies: false);
            }
        }
        else
        {
            StopWriting();
            if (!same) CloseSheet();
            CheckDone();
        }
        ShowStop();
        ShowHint();
    }

#if DEBUG
    internal string TestJob => _job is not { } j ? "" : $"{(j.Writing ? "escrevendo" : "pesquisando")} {j.Shown}/{j.Body.Length} fotos {j.Photos.Count(p => p.Value != null)}/{j.Wanted.Count}";
    internal string TestJobPrompt => _job?.Prompt ?? "";
    internal void TestStopJob() => StopJob();
    internal static List<string> TestLines(string body, int shown, Dictionary<string, string?> photos)
    {
        var j = new Job { Body = body, Shown = shown };
        j.Wanted.AddRange(photos.Keys);
        foreach (var (k, v) in photos) if (v != "?") j.Photos[k] = v;
        return LinesOf(j, shown < 0);
    }
#endif
}
