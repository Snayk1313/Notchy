#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// The conversation card of Notificações (NOTCHY_CHATCARDTEST, ~40 s): closed, open, a message arriving, "Ver mais", a long one,
/// cleared and back; the scroll that follows the newest. Made-up notifications, no real click.
/// </summary>
public partial class MainWindow
{
    private Notice? _noticeOpenedForTest; // (the last one a click sent to its app)

    /// <summary>Clicks the "▾" of a conversation's card (or a stack) in Notificações, as the mouse would.</summary>
    private void TestToggleChat(string app, string title)
    {
        var part = _noticesKept!.Chats[(app, title)].parts[0];
        if (part is Border card) TestUp(((Panel)((Border)((Panel)card.Child).Children[0]).Child).Children[1]);
        else ((Panel)part).Children[1].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = PreviewMouseLeftButtonUpEvent });
    }

    private static void TestUp(UIElement on) => on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });

    /// <summary>A vertical drag as <see cref="SwipeToClear"/> passes it on, without a mouse.</summary>
    private sealed record TestDrag(NoticeFollow Follow, LivePull Live)
    {
        public void Move(double dy) { if (!Follow.Move(dy)) Live.Update(dy); }
        public void LetGo() => Follow.LetGo();
        public void Pull(double dy) { Move(dy); LetGo(); }
    }

    /// <summary>Every frame of the next <paramref name="ms"/>, put on one picture only afterwards (filme_name.png, each with its time).</summary>
    private async Task FilmAsync(string folder, string name, int ms, Action start, Action<double>? each = null)
    {
        var root = (FrameworkElement)Content;
        var frames = new List<(double at, System.Windows.Media.Imaging.RenderTargetBitmap picture)>();
        var clock = new System.Diagnostics.Stopwatch();
        void Frame(object? sender, EventArgs e)
        {
            double at = clock.Elapsed.TotalMilliseconds;
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            each?.Invoke(at);
            root.UpdateLayout();
            picture.Render(root);
            frames.Add((at, picture));
        }
        clock.Start();
        start();
        CompositionTarget.Rendering += Frame;
        await Task.Delay(ms);
        CompositionTarget.Rendering -= Frame;
        // twelve of them, spread over the time, on one picture
        const int W = 540, H = 370, Cols = 4, Count = 12;
        var sheet = new DrawingVisual();
        using (var dc = sheet.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5B, 0x2A, 0x86)), null, new Rect(0, 0, W * Cols, H * Count / Cols));
            for (int i = 0; i < Count && frames.Count > 0; i++)
            {
                var (at, picture) = frames[Math.Min(frames.Count - 1, (int)Math.Round(i * (frames.Count - 1) / (Count - 1.0)))];
                var part = new System.Windows.Media.Imaging.CroppedBitmap(picture, new Int32Rect(OnSide ? PlaceRight ? picture.PixelWidth - W : 0 : (picture.PixelWidth - W) / 2, OnSide ? Math.Max(0, picture.PixelHeight - H) : 0, W, Math.Min(H, picture.PixelHeight)));
                dc.DrawImage(part, new Rect(i % Cols * W, i / Cols * H, W, part.PixelHeight));
                dc.DrawText(new FormattedText($"{at:0} ms", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.Yellow, 1), new Point(i % Cols * W + 6, i / Cols * H + H - 22));
            }
        }
        var whole = new System.Windows.Media.Imaging.RenderTargetBitmap(W * Cols, H * Count / Cols, 96, 96, PixelFormats.Pbgra32);
        whole.Render(sheet);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(whole));
        using var file = File.Create(Path.Combine(folder, $"filme_{name}.png"));
        png.Save(file);
    }

    private async Task ChatCardTestAsync(string folder)
    {
        string log = Path.Combine(folder, "balões.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}"); }
        Check("apps de mensagem", IsChatApp("WhatsApp Beta") && IsChatApp("Microsoft Teams") && IsChatApp("telegram") && !IsChatApp("Gmail") && !IsChatApp("SignalRGB") && !IsChatApp("Google Chrome"));
        await Task.Delay(2500);
        _notices.History.Clear();
        var now = DateTime.Now;
        uint id = 1;
        var wa = Color.FromRgb(0x25, 0xD3, 0x66);
        Notice N(string app, string who, string body, double ago) => new(id++, app, "", who, body, DateTime.Now.AddMinutes(-ago), null, false) { Accent = app == "WhatsApp" ? wa : null };
        foreach (var (app, who, body, ago) in new[]
        {
            ("Gmail", "Fatura", "Sua fatura chegou", 300.0), ("Gmail", "Fatura", "Sua fatura vence amanhã", 200), ("WhatsApp", "Bruno", "Te mandei o endereço", 90),
            ("WhatsApp", "Carlos", "Oii, tudo bem?", 60), ("WhatsApp", "Carlos", "Você vai hoje?", 59), ("WhatsApp", "Carlos", "O pessoal marcou às 20h", 57), ("WhatsApp", "Carlos", "Ah, e leva um casaco", 50),
            ("WhatsApp", "Carlos", "Tá esfriando 🥶", 49), ("WhatsApp", "Carlos", "Viu minha mensagem?", 30),
            ("WhatsApp", "Carlos", "Se quiser eu passo aí pra te buscar, é caminho. Só me avisa até umas 19h, porque antes preciso passar no mercado e pegar o bolo 🎂", 20), ("WhatsApp", "Carlos", "Tô saindo 🚗", 10),
            ("WhatsApp", "João", "Bora?", 9), ("WhatsApp", "João", "Responde aí", 8), ("WhatsApp", "Pai", "Me liga", 7), ("WhatsApp", "Rafael", "Já chegou?", 6), ("WhatsApp", "Rafael", "Me avisa 🎉", 5),
        }) _notices.AddLocal(N(app, who, body, ago));
        _forcedState = IslandState.Expanded;
        UpdateState();
        SelectTab(Tab.Home, false);
        await Task.Delay(1200);
        OpenSubPage(Loc.T("notif.title"), NoticesPageForBell);
        await ShotAsync(folder, "bal_1_fechado", 1200);

        Border Card() => (Border)_noticesKept!.Chats[("WhatsApp", "Carlos")].parts[0];
        Panel Bubbles() => _noticeStackClosers.TryGetValue(Card(), out var c) ? c.Bubbles! : null!;
        string[] Texts() => Bubbles().Children.OfType<Border>().Select(b => _emojiTexts.TryGetValue(TextOf(b), out var all) ? all : TextOf(b).Text).ToArray();
        TextBlock TextOf(Border b) => (TextBlock)((Panel)((Grid)b.Child).Children[0]).Children[0];
        ScrollViewer Sv() => FindScroller(_subPage)!;
        double Bottom(FrameworkElement e) => e.TranslatePoint(new Point(0, e.ActualHeight), Sv()).Y;
        FrameworkElement Newest() => (FrameworkElement)Bubbles().Children[^1];
        bool InView(FrameworkElement e) => Bottom(e) - e.ActualHeight >= -1 && Bottom(e) <= Sv().ViewportHeight + 1;
        TextBlock Pill(string text) => TestFind<TextBlock>(Card(), t => t.Text == text)!;
        void ClickPill(string text) => TestUp((UIElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(Pill(text))));

        Check("fechado não monta balão", Bubbles().Children.Count == 0);
        Check("e-mail repetido continua pilha", _noticesKept!.Chats[("Gmail", "Fatura")].parts[0] is StackPanel);
        Check("uma só mensagem continua linha", !_noticeStackClosers.TryGetValue(_noticesKept.Chats[("WhatsApp", "Bruno")].parts[0], out _));
        Check("contador fechado", TestFind<TextBlock>(Card(), t => t.Text == "+7") != null);

        // a click on the message goes to the app (these have none: nothing opens), the conversation stays closed
        _noticeOpenedForTest = null;
        TestUp(((Panel)Card().Child).Children[0]);
        Check("fechado: o clique abre a mensagem mais nova", _noticeOpenedForTest?.Body == "Tô saindo 🚗" && !_noticeOpenStacks.Contains("WhatsApp\nCarlos"), $"{_noticeOpenedForTest?.Body}");

        // every frame while it opens: the scroll only goes down, with no jump
        var steps = new List<double>();
        EventHandler frame = (_, _) => steps.Add(Sv().VerticalOffset);
        CompositionTarget.Rendering += frame;
        TestToggleChat("WhatsApp", "Carlos");
        await ShotAsync(folder, "bal_2_abrindo", 140);
        await Task.Delay(700);
        CompositionTarget.Rendering -= frame;
        await ShotAsync(folder, "bal_3_aberto", 10);
        Check("cinco últimas, a mais nova embaixo", Texts().Length == 5 && Texts()[^1] == "Tô saindo 🚗" && Texts()[0] == "Ah, e leva um casaco", string.Join(" | ", Texts()));
        double jump = steps.Zip(steps.Skip(1), (a, b) => b - a).DefaultIfEmpty().Max(), back = steps.Zip(steps.Skip(1), (a, b) => b - a).DefaultIfEmpty().Min();
        Check("rolou sozinha até a mais nova", InView(Newest()) && Sv().VerticalOffset > 0, $"rolagem {Sv().VerticalOffset:0}/{Sv().ScrollableHeight:0}, fim do balão {Bottom(Newest()):0} de {Sv().ViewportHeight:0}");
        Check("rolagem só desce", back > -1, $"maior passo {jump:0} px, menor {back:0} px, {steps.Count} quadros");

        TestUp(Bubbles().Children[1]);
        Check("balão: o clique abre a mensagem dele", _noticeOpenedForTest?.Body == "Tá esfriando 🥶", $"{_noticeOpenedForTest?.Body}");

        // a message with it open: at the end, it follows, and only its bubble is made
        var kept4 = Bubbles().Children.OfType<Border>().Skip(1).ToList();
        _notices.AddLocal(N("WhatsApp", "Carlos", "Cheguei 🎉", 0));
        await ShotAsync(folder, "bal_4_chegando", 120);
        await ShotAsync(folder, "bal_5_chegou", 700);
        Check("chegou uma", Texts().Length == 5 && Texts()[^1] == "Cheguei 🎉", string.Join(" | ", Texts()));
        Check("só o balão dela foi feito", Bubbles().Children.OfType<Border>().Take(4).SequenceEqual(kept4));
        Check("no fim, acompanha", InView(Newest()), $"fim {Bottom(Newest()):0} de {Sv().ViewportHeight:0}");

        if (Environment.GetEnvironmentVariable("NOTCHY_CHATFILM") == "1")
        {
            for (int i = 0; i < 8; i++) _notices.AddLocal(N("WhatsApp", "Carlos", $"recado número {i}", 0));
            await Task.Delay(800);
            void Pills(bool more) => TestUp((UIElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(TestFind<TextBlock>(Card(), t => t.Text == Loc.T("notif.chat.less") || more && t.Text.StartsWith("Ver mais"))!)));
            await FilmAsync(folder, "mais", 450, () => Pills(true));
            await Task.Delay(500);
            await FilmAsync(folder, "menos", 450, () => Pills(false));
            await Task.Delay(500);
            _notices.AddLocal(N("WhatsApp", "Carlos", "Se quiser eu passo aí pra te buscar, é caminho. Só me avisa até umas 19h, porque antes preciso passar no mercado e pegar o bolo 🎂", 0));
            _notices.AddLocal(N("WhatsApp", "Carlos", "Cheguei 🎉", 0));
            await Task.Delay(900);
            foreach (var (name, way) in new[] { ("puxar_abre", 1), ("puxar_fecha", -1) })
            {
                var b = Bubbles().Children.OfType<Border>().First(b => b.HorizontalAlignment == HorizontalAlignment.Stretch);
                b.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = PreviewMouseDownEvent });
                _noticeFollow.TryGetValue(Card(), out var f);
                bool held = true;
                await FilmAsync(folder, name, 700, () => { }, at =>
                {
                    if (!held) return;
                    if (held = at < 350) f!.Move(way * (8 + at / 350 * 34)); // (slowly, then let go)
                    else f!.LetGo();
                });
                await Task.Delay(400);
            }
            return;
        }
        double foot = Bottom((FrameworkElement)Pill(Loc.T("notif.openin").Replace("{0}", "WhatsApp")));
        ClickPill(Loc.F("notif.chat.more", 4));
        await ShotAsync(folder, "bal_6_ver_mais", 700);
        Check("ver mais: todas", Texts().Length == 9 && Texts()[0] == "Oii, tudo bem?", $"{Texts().Length}");
        Check("os botões ficam no lugar", Math.Abs(Bottom((FrameworkElement)Pill(Loc.T("notif.openin").Replace("{0}", "WhatsApp"))) - foot) < 3);

        ClickPill(Loc.T("notif.chat.less"));
        await Task.Delay(700);
        Check("ver menos", Texts().Length == 5);

        var lng = Bubbles().Children.OfType<Border>().First(b => b.HorizontalAlignment == HorizontalAlignment.Stretch);
        double one = lng.ActualHeight;
        TestUp(More());
        Border More() => (Border)((Panel)((Grid)lng.Child).Children[1]).Children[1];
        await ShotAsync(folder, "bal_7_longa", 700);
        Check("longa mostra tudo e Copiar", lng.ActualHeight > one * 2 && TestFind<TextBlock>(lng, t => t.Text == Loc.T("chat.copy")) != null && InView(lng), $"{one:0} → {lng.ActualHeight:0}");
        TestUp(More());
        await Task.Delay(700);
        TestUp(lng);
        Check("longa: o clique no texto abre a mensagem", _noticeOpenedForTest?.Body.StartsWith("Se quiser") == true);
        Check("longa fecha", Math.Abs(lng.ActualHeight - one) < 1);

        // pulled (the drag itself without a mouse: where it was pressed, then how far it went)
        TestDrag Press(UIElement on)
        {
            on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = PreviewMouseDownEvent }); // (the one that goes down the tree; the left-button one comes from it)
            _noticeFollow.TryGetValue(Card(), out var follow);
            return new TestDrag(follow!, new LivePull(RowPull(Card())!));
        }
        bool ChatOpen() => _noticeOpenStacks.Contains("WhatsApp\nCarlos");
        double ArrowAt() => More().TranslatePoint(new Point(), lng).Y;
        double arrow = ArrowAt();
        var drag = Press(TextOf(lng));
        for (int y = 8; y <= 30; y += 2) drag.Move(y);
        await ShotAsync(folder, "bal_7b_puxando", 100);
        Check("a borda segue o mouse", Math.Abs(lng.ActualHeight - (one + 22)) < 1, $"{one:0} → {lng.ActualHeight:0}");
        drag.Move(40);
        drag.LetGo();
        await ShotAsync(folder, "bal_7c_puxada", 700);
        Check("puxar para baixo abre só o balão", lng.ActualHeight > one * 2 && ChatOpen(), $"{one:0} → {lng.ActualHeight:0}");
        Check("a setinha não sai de cima", Math.Abs(ArrowAt() - arrow) < 1, $"{arrow:0.0} → {ArrowAt():0.0}");
        Press(TextOf(lng)).Pull(-40);
        await Task.Delay(700);
        drag = Press(TextOf(lng));
        drag.Move(40);
        drag.Move(5);
        drag.LetGo();
        await Task.Delay(700);
        Check("voltou no mesmo arrasto: recolhe", Math.Abs(lng.ActualHeight - one) < 1 && ChatOpen());
        Press(TextOf(lng)).Pull(40);
        await Task.Delay(120); // (still opening)
        Press(TextOf(lng)).Pull(-40);
        await Task.Delay(700);
        Check("puxar para cima recolhe só o balão", Math.Abs(lng.ActualHeight - one) < 1 && ChatOpen());
        drag = Press(TextOf(lng));
        drag.Move(-40);
        Check("já recolhido: recolhe a conversa", !ChatOpen());
        drag.Move(0);
        drag.LetGo();
        await Task.Delay(700);
        Check("e voltando, abre a conversa, não o balão", ChatOpen() && Math.Abs(lng.ActualHeight - one) < 1);
        Press(Bubbles().Children[^1]).Pull(-40);
        await Task.Delay(700);
        Check("balão curto: recolhe a conversa", !ChatOpen());
        Press(((Panel)Card().Child).Children[0]).Pull(40);
        await Task.Delay(700);
        Check("no topo do cartão: abre a conversa", ChatOpen());

        // cleared whole, "Desfazer" where it was, and back
        var all = LiveNotices("WhatsApp").Where(n => n.Title == "Carlos").ToList();
        ClearNotices(all, Loc.F("notif.cleared.chat", "Carlos"), null, here: true);
        await ShotAsync(folder, "bal_8_limpa", 700);
        Check("limpa inteira, Desfazer no lugar", !LiveNotices(null).Any(n => n.Title == "Carlos") && TestFind<TextBlock>(_subPage, t => t.Text == Loc.F("notif.cleared.chat", "Carlos") && t.FontSize == 11.5) != null);
        UndoNoticeClear();
        await ShotAsync(folder, "bal_9_desfeita", 700);
        Check("desfeita: todas de volta", LiveNotices(null).Count(n => n.Title == "Carlos") == all.Count && Card().Opacity == 1);

        // closed and opened quickly: it ends as the last click says
        if (_noticeOpenStacks.Contains("WhatsApp\nCarlos")) TestToggleChat("WhatsApp", "Carlos");
        await Task.Delay(120);
        TestToggleChat("WhatsApp", "Carlos");
        await Task.Delay(120);
        TestToggleChat("WhatsApp", "Carlos");
        await ShotAsync(folder, "bal_A_fechado", 700);
        Check("cliques rápidos: fechado", Card().ActualHeight < 48, $"{Card().ActualHeight:0} px");

        // reading further up a long one, another arrives: what's being read doesn't move
        for (int i = 0; i < 14; i++) _notices.AddLocal(N("WhatsApp", "Carlos", $"recado {i}", 0));
        TestToggleChat("WhatsApp", "Carlos");
        await Task.Delay(700);
        ClickPill(Loc.F("notif.chat.more", LiveNotices(null).Count(n => n.Title == "Carlos") - ChatBubbles));
        await Task.Delay(700);
        var first = (FrameworkElement)Bubbles().Children[1];
        Sv().ScrollToVerticalOffset(Sv().VerticalOffset + first.TranslatePoint(new Point(), Sv()).Y - 4);
        await Task.Delay(300);
        double readAt = Bottom(first);
        Check("(lendo acima: o fim não está à vista)", !InView(Newest()));
        _notices.AddLocal(N("WhatsApp", "Carlos", "Guardei um lugar", 0));
        await Task.Delay(800);
        Check("lendo mais acima, não sai do lugar", Math.Abs(Bottom(first) - readAt) < 3, $"{readAt:0} → {Bottom(first):0}");
        _notices.AddLocal(N("WhatsApp", "Pai", "Cadê você?", 0)); // (another conversation goes over it)
        await Task.Delay(800);
        Check("outra conversa passa na frente, idem", Math.Abs(Bottom(first) - readAt) < 3, $"{readAt:0} → {Bottom(first):0}");
        await ShotAsync(folder, "bal_A2_lendo", 10);

        // the biggest one there can be (60), as it opens with a click
        _notices.History.Clear();
        for (int i = 0; i < 60; i++) _notices.AddLocal(N("WhatsApp", "Grupo 🤓", $"🔥 mensagem {i} 🏷️ com um texto comprido que não cabe na linha do balão da ilha, para cortar", 60 - i));
        RefreshNoticesPage();
        await Task.Delay(900);
        async Task<string> Time(Action click)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            click();
            double at = clock.Elapsed.TotalMilliseconds;
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
            double ms = clock.Elapsed.TotalMilliseconds;
            await Task.Delay(700);
            return $"{at:0}/{ms:0}";
        }
        var group = (Border)_noticesKept!.Chats[("WhatsApp", "Grupo 🤓")].parts[0];
        var ms = new List<string>();
        for (int i = 0; i < 4; i++) ms.Add(await Time(() => TestToggleChat("WhatsApp", "Grupo 🤓")));
        ms.Add(await Time(() => TestToggleChat("WhatsApp", "Grupo 🤓")));
        ms.Add(await Time(() => TestUp((UIElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(TestFind<TextBlock>(group, t => t.Text == Loc.F("notif.chat.more", 55))!)))));
        ms.Add(await Time(() => _notices.AddLocal(N("WhatsApp", "Grupo 🤓", "mais uma 🔥", 0))));
        File.AppendAllText(log, $"tempos clique/até a tela (ms) — abrir, fechar, abrir, fechar, abrir, ver mais 15, chega uma: {string.Join("  ", ms)}\n");
        await ShotAsync(folder, "bal_B_60", 10);
        File.AppendAllText(log, $"{fails} erros\n");
    }
}
#endif
