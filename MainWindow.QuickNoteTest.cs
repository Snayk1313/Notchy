#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Notchy;

/// <summary>The quick note (NOTCHY_QUICKNOTETEST, ~25 s): shown without taking the keyboard, keys sent to its box, notes in the test folder.</summary>
public partial class MainWindow
{
    private async Task QuickNoteTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        _notesDontCommit = NotesWindow.DontCommit = true;
        string log = Path.Combine(folder, "rapida.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}");
        }
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new();
        File.WriteAllText(Path.Combine(dir, "Ideias.md"), "começo");
        File.WriteAllText(Path.Combine(dir, "Compras da semana no mercado.md"), "café");
        File.SetLastWriteTime(Path.Combine(dir, "Compras da semana no mercado.md"), DateTime.Now.AddHours(-1));
        string quick = Path.Combine(dir, Loc.T("notes.quick") + ".md");
        _media.Fake("", "", false); // (whatever really plays stays out of the test)
        await Task.Delay(4000); // (the hello wave first)
        void Key_(Key k) => _quickBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, k) { RoutedEvent = PreviewKeyDownEvent });
        bool Fits() => Math.Abs(Island.ActualHeight - _topHidden - _quickHeight) < 1 && Math.Abs(Island.ActualWidth - QuickWidth) < 1;

        Check("atalho padrão", S.NotesQuickHotkey == "Win+Alt+Q", S.NotesQuickHotkey);
        ShowQuickNote();
        await ShotAsync(folder, "q1_vazia", 900);
        Check("abre em cartão", _compactMode == CompactMode.QuickNote && _state == IslandState.Compact && Fits(), $"{Island.ActualWidth:0}x{Island.ActualHeight - _topHidden:0} / {_quickHeight:0}");
        Check("destinos: Rápidas e as 2 últimas", string.Join("|", _quickNotes.Select(n => n.title)) == Loc.T("notes.quick") + "|Ideias|Compras da semana no mercado");
        double three = _quickHeight;
        _quickBox.Text = "Comprar pilha para o controle e ver se tem bateria recarregável\nsegunda linha";
        _quickBox.CaretIndex = _quickBox.Text.Length;
        await ShotAsync(folder, "q2_escrita", 500);
        Check("três linhas não mudam o tamanho", Math.Abs(_quickHeight - three) < 1);
        _quickBox.Text += "\nterceira\nquarta\nquinta";
        await ShotAsync(folder, "q3_cresce", 700);
        Check("cresce com o texto", _quickHeight > three + 40 && Fits(), $"{three:0} → {_quickHeight:0}");
        _hoverActive = true;
        _volumeOsdUntil = DateTime.UtcNow.AddSeconds(1);
        UpdateState();
        Check("mouse em cima e volume não tomam o lugar", _compactMode == CompactMode.QuickNote && _state == IslandState.Compact);
        _volumeOsdUntil = DateTime.MinValue;

        // Esc: closed, the text waits (also on disk)
        Key_(Key.Escape);
        await Task.Delay(700);
        Check("Esc fecha", !_quickShown && _compactMode != CompactMode.QuickNote && _state != IslandState.Expanded, $"{_state} {_compactMode}");
        Check("nada foi guardado ainda", !File.Exists(quick));
        ShowQuickNote();
        Check("o texto voltou", _quickBox.Text.EndsWith("quinta"));

        _quickBox.Text = "Comprar pilha\npara o controle";
        Key_(Key.Enter);
        await ShotAsync(folder, "q4_guardada", 700);
        string got = File.Exists(quick) ? File.ReadAllText(quick).Replace("\r\n", "\n") : "nada";
        Check("Enter guarda em Rápidas, com dia e hora", System.Text.RegularExpressions.Regex.IsMatch(got, @"^\d\d/\d\d \d\d:\d\d  Comprar pilha\npara o controle$"), got);
        Check("diz onde foi", _quickDone.IsVisible && Fits() && _quickHeight < three, $"{_quickHeight:0}");
        for (int i = 0; i < 40 && _quickShown; i++) { _clickOpened = false; await Task.Delay(100); }
        Check("fecha sozinha", !_quickShown);

        // a second one goes under the first; Tab: another note
        ShowQuickNote();
        Check("vem vazia", _quickBox.Text == "");
        _quickBox.Text = "Ligar para o contador";
        Key_(Key.Enter);
        Check("a segunda vai embaixo da primeira", File.ReadAllLines(quick).Length == 3 && !File.Exists(Path.Combine(dir, Loc.T("notes.quick") + " 2.md")));
        ShowQuickNote(); // (over "Guardado")
        await Task.Delay(600);
        Check("de novo por cima do Guardado", _compactMode == CompactMode.QuickNote && Fits() && _quickWriting.IsVisible, $"{Island.ActualHeight - _topHidden:0} / {_quickHeight:0}");
        _quickBox.Text = "uma ideia";
        while (Keyboard.Modifiers != ModifierKeys.None) await Task.Delay(50); // (the real keyboard: whoever is working may be holding Ctrl)
        Key_(Key.Tab);
        await ShotAsync(folder, "q5_tab", 300);
        Key_(Key.Enter);
        Check("Tab: vai para Ideias, sem hora", File.ReadAllText(Path.Combine(dir, "Ideias.md")).Replace("\r\n", "\n") == "começo\numa ideia");
        CloseQuickNote();

        // couldn't be written: the text stays
        ShowQuickNote();
        _quickBox.Text = "não perder isto";
        using (new FileStream(quick, FileMode.Open, FileAccess.Read, FileShare.None)) Key_(Key.Enter);
        Check("não deu para guardar: o texto continua ali", _quickShown && !_quickKept && _quickBox.Text == "não perder isto" && _quickTip.Text == Loc.T("notes.quick.failed"), _quickTip.Text);
        await ShotAsync(folder, "q6_falhou", 300);
        CloseQuickNote();

        await QuickMusicTestAsync(folder, (w, ok, got) => Check(w, ok, got));

        // on a side
        var place0 = S.Place;
        S.Place = IslandPlace.Left;
        ApplySettings();
        await Task.Delay(1500);
        ShowQuickNote();
        await ShotAsync(folder, "q7_lado", 1000);
        Check("de lado: o mesmo cartão", Fits(), $"{Island.ActualWidth:0}x{Island.ActualHeight:0}");
        CloseQuickNote();
        await Task.Delay(500);
        await QuickMusicTestAsync(folder, (w, ok, got) => Check(w, ok, got));
        S.Place = place0;
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} erro(s)") + Environment.NewLine);
    }

    /// <summary>With music: the pill goes down and comes back, watched frame by frame (no jump, the same panel in the same place).</summary>
    private async Task QuickMusicTestAsync(string folder, Action<string, bool, string> check)
    {
        string at = OnSide ? "lado" : "topo";
        _quickBox.Text = "";
        NoteDrafts.Delete(QuickDraft);
        _media.Fake("Luzes da Avenida", "Banda Norte", true);
        await Task.Delay(1500);
        void Line(string text)
        {
            _lines = new() { new LyricLine(TimeSpan.Zero, text) };
            _titleUntil = DateTime.MinValue;
            _lineIdx = -5;
        }
        Line("e a cidade acende devagar lá fora");
        await ShotAsync(folder, $"m1_{at}_antes", 900);
        var watch = new System.Collections.Generic.List<(double cover, double islandH, double islandW, double split, bool pill)>();
        double Cover() => CompactArt.IsVisible ? CompactArt.TransformToAncestor(this).Transform(new Point(0, 0)).Y : double.NaN;
        void Sample(object? s, EventArgs e) => watch.Add((Cover(), Island.ActualHeight - _topHidden, Island.ActualWidth, _quickSplit, _quickPillOn));
        async Task<double> Watch(string what, Action act)
        {
            watch.Clear();
            double before = Cover();
            System.Windows.Media.CompositionTarget.Rendering += Sample;
            act();
            await Task.Delay(700);
            System.Windows.Media.CompositionTarget.Rendering -= Sample;
            double jump = 0, last = before, back = 0, way = Math.Sign(watch[^1].cover - before);
            foreach (var w in watch) { jump = Math.Max(jump, Math.Abs(w.cover - last)); back = Math.Max(back, (last - w.cover) * way); last = w.cover; }
            File.AppendAllLines(Path.Combine(folder, $"quadros_{at}.txt"), watch.Select(w => $"{what}  capa {w.cover:0.0}  ilha {w.islandW:0}x{w.islandH:0}  {w.split:0.00} {w.pill}").Prepend(""));
            double trip = Math.Abs(watch[^1].cover - before);
            check($"{at}: {what}: a capa nunca some, nem volta atrás, nem pula", !double.IsNaN(jump) && back < 1 && jump < trip * 0.45, $"andou {trip:0}, maior passo {jump:0.0}, volta {back:0.0}, {watch.Count} quadros");
            return last;
        }
        double home = Cover();
        var size = new Size(Island.ActualWidth, Island.ActualHeight);
        await Watch("abrir", ShowQuickNote);
        await ShotAsync(folder, $"m2_{at}_aberta", 100);
        check($"{at}: a nota em cima e a música na pílula", _quickPillOn && _quickPanel.Opacity == 1 && Math.Abs(Island.ActualWidth - QuickWidth) < 1, "");
        Line("e se a noite demorar a passar eu conto as luzes da avenida inteira, uma por uma, até o dia clarear de novo na janela do quarto");
        await ShotAsync(folder, $"m3_{at}_comprida", 700);
        check($"{at}: linha comprida: 4 linhas no lado, a largura da nota no topo", (OnSide ? _quickPill.ActualWidth > 110 && _quickPill.ActualWidth <= QuickWidth && CompactText.ActualHeight < 4.5 * CompactText.FontSize * CompactText.FontFamily.LineSpacing : Math.Abs(_quickPill.ActualWidth - QuickWidth) < 1) && Math.Abs(Island.ActualWidth - QuickWidth) < 1, $"{_quickPill.ActualWidth:0}x{_quickPill.ActualHeight:0}");
        double bottom = _quickPill.TransformToAncestor(this).TransformBounds(new Rect(0, 0, _quickPill.ActualWidth, _quickPill.ActualHeight)).Bottom;
        Rect Text() => CompactText.TransformToAncestor(this).TransformBounds(new Rect(0, 0, CompactText.ActualWidth, CompactText.ActualHeight));
        Rect Note() => Island.TransformToAncestor(this).TransformBounds(new Rect(0, 0, Island.ActualWidth, Island.ActualHeight));
        check($"{at}: a letra comprida cabe na janela", bottom <= ActualHeight - 7 && Text().Bottom < bottom, $"fim {bottom:0} de {ActualHeight:0}, subiu {_quickLift:0}");
        // the worst: a very long line, then the note at its six lines
        Line(string.Concat(System.Linq.Enumerable.Repeat("e eu conto as luzes da avenida inteira, uma por uma, até clarear ", 6)).Trim());
        await Task.Delay(700);
        _quickBox.Text = "um\ndois\ntrês\nquatro\ncinco\nseis";
        await ShotAsync(folder, $"m3b_{at}_enorme", 700);
        bottom = _quickPill.TransformToAncestor(this).TransformBounds(new Rect(0, 0, _quickPill.ActualWidth, _quickPill.ActualHeight)).Bottom;
        check($"{at}: a letra enorme e a nota cheia também", bottom <= ActualHeight - 7 && (!OnSide || Text().Bottom < bottom && CompactViz.TransformToAncestor(this).Transform(new Point(0, 14)).Y < bottom) && Note().Top >= (OnSide ? 7 : -40), $"nota {Note().Top:0}-{Note().Bottom:0}, pílula {_quickPill.ActualWidth:0}x{_quickPill.ActualHeight:0} até {bottom:0} de {ActualHeight:0}");
        _quickBox.Text = "";
        _lines = new() { new LyricLine(TimeSpan.FromHours(9), "depois") }; // (nothing sung now)
        _lineIdx = -5;
        await ShotAsync(folder, $"m4_{at}_sem_letra", 600);
        check($"{at}: sem letra: o nome da música, sem outro par de olhos", ShownText(CompactText).StartsWith("Luzes") && !CompactFaceVisible, ShownText(CompactText));
        foreach (var text in new[] { "e se a noite demorar a passar eu conto as luzes da avenida inteira", "curta", "e a cidade acende devagar lá fora" })
        {
            Line(text);
            await Task.Delay(600);
            check($"{at}: a pílula tem o tamanho da linha", Math.Abs(_quickPill.Height - MusicSize.Height) < 1 && Math.Abs(_quickPill.Width - MusicSize.Width) < 1, $"{_quickPill.Width:0}x{_quickPill.Height:0}");
        }
        double end = await Watch("fechar", CloseQuickNote);
        await ShotAsync(folder, $"m5_{at}_depois", 100);
        check($"{at}: a ilha voltou igual", !_quickPillOn && _compactMode == CompactMode.Music && Math.Abs(end - home) < 1 && Math.Abs(Island.ActualWidth - size.Width) < 1 && Math.Abs(Island.ActualHeight - size.Height) < 1 && CompactPanel.Opacity == 1 && CompactPanel.Parent == PanelsHost && IslandDrop.Y == 0 && _lyricPillWidth == LyricPillWidth, $"{Island.ActualWidth:0}x{Island.ActualHeight:0}, capa {end:0.0} / {home:0.0}");

        // a long line: the island has its full room; with the note, less; and back, the cover and the wave always at the pill's ends
        Line("e se a noite demorar a passar eu conto as luzes da avenida inteira, uma por uma, até o dia clarear");
        await Task.Delay(900);
        double wide = Island.ActualWidth, tall = Island.ActualHeight, off = 0;
        void Ends(object? s, EventArgs e)
        {
            if (!_quickPillOn || OnSide) return;
            double x = CompactArt.TransformToAncestor(_quickPill).Transform(new Point(0, 0)).X, r = _quickPill.ActualWidth - CompactViz.TransformToAncestor(_quickPill).Transform(new Point(CompactViz.ActualWidth, 0)).X;
            off = Math.Max(off, Math.Max(Math.Abs(x - 16), Math.Abs(r - 14)));
        }
        System.Windows.Media.CompositionTarget.Rendering += Ends;
        ShowQuickNote();
        await Task.Delay(2600); // (sliding by now)
        double pillW = _quickPill.ActualWidth, pillH = _quickPill.ActualHeight;
        CloseQuickNote();
        await ShotAsync(folder, $"m7_{at}_volta", 130);
        await Task.Delay(600);
        System.Windows.Media.CompositionTarget.Rendering -= Ends;
        check($"{at}: linha comprida, ida e volta", (OnSide ? pillH < tall : Math.Abs(pillW - QuickWidth) < 1 && wide > 600) && Math.Abs(Island.ActualWidth - wide) < 1 && Math.Abs(Island.ActualHeight - tall) < 1 && !_quickPillOn, $"ilha {wide:0}x{tall:0}, pílula {pillW:0}x{pillH:0}, volta {Island.ActualWidth:0}x{Island.ActualHeight:0}");
        check($"{at}: capa e ondas sempre nas pontas", off < 30, $"{off:0}");
        Line("e a cidade acende devagar lá fora");
        await Task.Delay(700);

        // opened again halfway back; kept with Enter; the music stops and comes back
        ShowQuickNote();
        await Task.Delay(500);
        CloseQuickNote();
        await Task.Delay(120);
        ShowQuickNote();
        await Task.Delay(600);
        check($"{at}: aberta de novo no meio da volta", _quickShown && _quickPillOn && !_quickLeaving && _quickSplit == 1 && Math.Abs(Island.ActualWidth - QuickWidth) < 1, "");
        _quickBox.Text = "com música";
        KeepQuick();
        await ShotAsync(folder, $"m6_{at}_guardada", 700);
        ShowQuickNote();
        await Task.Delay(600);
        // it stops: the pill only fades, and nothing of the music shows over the note (seen frame by frame: it lasted a blink)
        int over = 0; double worst = 0, last = 1, rise = 0;
        void Out(object? s, EventArgs e)
        {
            if (CompactPanel.Parent == PanelsHost && CompactPanel.IsVisible && CompactPanel.Opacity > 0.01) { over++; worst = Math.Max(worst, CompactPanel.Opacity); }
            double pill = _quickPill.IsVisible ? _quickPill.Opacity : 0;
            rise = Math.Max(rise, pill - last);
            last = pill;
        }
        System.Windows.Media.CompositionTarget.Rendering += Out;
        _media.Fake("Luzes da Avenida", "Banda Norte", false);
        await Task.Delay(2500);
        System.Windows.Media.CompositionTarget.Rendering -= Out;
        check($"{at}: a música parou: nada dela pisca por cima da nota", over == 0 && rise < 0.01, $"{over} quadros, até {worst:0.00}, pílula reacende {rise:0.00}");
        check($"{at}: a música parou: a pílula sai, a nota fica", !_quickPillOn && _quickShown && CompactPanel.Parent == PanelsHost, "");
        _media.Fake("Luzes da Avenida", "Banda Norte", true);
        await Task.Delay(500);
        check($"{at}: a música voltou: a pílula também", _quickPillOn && _quickPill.Opacity == 1, "");
        CloseQuickNote();
        await Task.Delay(700);
        check($"{at}: no fim, só a ilha da música", !_quickPillOn && !_quickLeaving && _compactMode == CompactMode.Music && _quickPill.Visibility != Visibility.Visible, $"{_state} {_compactMode}");
        _media.Fake("", "", false);
        await Task.Delay(500);
    }
}
#endif
