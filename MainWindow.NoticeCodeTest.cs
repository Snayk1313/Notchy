#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// Copying a code from its notification (NOTCHY_CODETEST, ~100 s): what counts as a code, then the button with the island
/// resting, with music, with Claude and a download, open, on both sides and in full screen; and in the bell's list.
/// </summary>
public partial class MainWindow
{
    private async Task CodeTestAsync(string folder)
    {
        string log = Path.Combine(folder, "codigo.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Note(string what) => File.AppendAllText(log, what + Environment.NewLine);
        void Check(string what, bool ok)
        {
            if (!ok) fails++;
            Note($"{(ok ? "OK    " : "FALHOU")} {what}");
        }
        foreach (var (title, body, want) in new (string, string, string?)[]
                 {
                     ("Seu código de verificação", "Use o código 482 913 para entrar. Ele vale por 10 minutos.", "482913"),
                     ("Conta", "482913 é seu código de acesso", "482913"),
                     ("Conta", "Código:482913. Não compartilhe.", "482913"),
                     ("Conta", "G-482913 é seu código de verificação", "482913"),
                     ("Seu código de acesso é 1234-5678", "", "12345678"),
                     ("Security code", "Your one-time code is A7K9P2", "A7K9P2"),
                     ("Verification", "Your code: 0042", "0042"),
                     ("Senha temporária", "Sua senha temporária é 7391", "7391"),
                     ("Código de acesso", "Pedido feito em 20/12/2026 às 14:30. Código 551234", "551234"),
                     ("Fatura", "Sua fatura de R$ 1500 vence em 2026", null),
                     ("Código de acesso", "Compra de R$ 1500 às 14:30 em 20/12/2026", null),
                     ("Código de rastreio", "Seu pacote 48291345 saiu", null),
                     ("Oferta", "Use o código DESC20 e ganhe desconto com o cupom", null),
                     ("Fale com a gente", "Código de acesso pelo telefone (11) 98765-4321", null),
                     ("Claude Code", "Terminou em 4500 ms", null),
                     ("Reunião", "Sala 1234 às 15h", null),
                 })
        {
            string? got = NoticeCode.Find(title, body);
            Check($"\"{title} | {body}\" → {got ?? "nada"}", got == want);
        }

        // (in memory only: tests never save the settings)
        if (!S.NotifyApps.Contains("Outlook")) S.NotifyApps.Add("Outlook");
        S.NotifyMuted.Remove("Outlook");
        (S.NotifyEnabled, S.NotifyQuiet, S.GameMode, S.NotifyFullscreen, S.ClaudeShowInCompact, S.ClaudePod) = (true, false, true, true, true, true);
        S.PlaceRules.Clear();
        // the clipboard is the user's: put back at the end (a picture or files in it can't be: then nothing is copied)
        bool mayCopy = Clipboard.ContainsText() || Clipboard.GetDataObject()?.GetFormats().Length is null or 0;
        string before = Clipboard.ContainsText() ? Clipboard.GetText() : "";
        Note($"área de transferência livre para o teste: {mayCopy}");

        uint id = 930000;
        Notice Mail(string body = "Use o código 482 913 para entrar na sua conta. Ele vale por 10 minutos.") =>
            new(id++, "Outlook", "", "Seu código de verificação", body, DateTime.Now, null, false) { Accent = Color.FromRgb(0x2F, 0x8C, 0xFF) };
        Task Shot(string name) => ShotAsync(folder, name, 0);
        Border Button() => (Border)(_noticeInPill ? _pillCodeSlot : _cardCodeSlot).Child;
        string Label(Border b) => ((TextBlock)((StackPanel)b.Child).Children[1]).Text;
        async Task Rest()
        {
            _noticeQueue.Clear();
            if (_noticeShown != null) DismissNotice();
            await Task.Delay(900);
        }

        foreach (string scene in new[] { "parada", "musica", "tudo", "aberta", "direita", "esquerda", "direita-tudo", "telacheia" })
        {
            bool music = scene is "musica" or "aberta" || scene.EndsWith("tudo"), all = scene.EndsWith("tudo"), full = scene == "telacheia";
            S.Place = scene.StartsWith("direita") ? IslandPlace.Right : scene == "esquerda" ? IslandPlace.Left : IslandPlace.Top;
            ApplySettings();
            _media.Fake(music ? "Waking up" : "", music ? "Teste" : "", music);
            _claude.FakeWorking(all);
            _transfers.Fake = all ? new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.42, 420_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70)) : null;
            PollTransfers();
            _forcedState = scene == "aberta" ? IslandState.Expanded : null;
            if (scene == "aberta") SelectTab(Tab.Music, false);
            _hiddenForFullscreen = full;
            ApplyFullscreenHide();
            UpdateState();
            await Task.Delay(2500);
            string IslandNow() => $"{_state}/{_compactMode} {Island.ActualWidth:0}x{Island.ActualHeight:0} claude={ClaudePod.Visibility} download={DownloadPod.Visibility}";
            string was = IslandNow();
            await Shot($"{scene}-0-antes");

            var mail = scene == "direita-tudo" ? Mail("Olá! Use o código 482 913 para entrar na sua conta. Ele vale por 10 minutos. Se não foi você que pediu, troque a sua senha e avise a nossa equipe de atendimento assim que puder, por favor. Obrigado!") : Mail();
            await FilmAsync(folder, $"{scene}-chega", 900, () => OnNotice(mail));
            await Task.Delay(300);
            await Shot($"{scene}-1-chegou");
            Check($"{scene}: {(full ? "cartão" : "bolha")} na tela", ReferenceEquals(_noticeShown, mail) && _noticeInPill != full);
            if (!full) Check($"{scene}: a ilha ficou como estava ({was} → {IslandNow()})", IslandNow() == was);
            var texts = full ? _noticeTexts : (FrameworkElement)_pillTitle.Parent;
            Check($"{scene}: botão com o código, ao lado do texto", Label(Button()) == "482 913"
                && texts.TranslatePoint(new Point(texts.ActualWidth, 0), this).X <= Button().TranslatePoint(new Point(), this).X + 0.5);
            Note($"       título cortado: {Trimmed(full ? _noticeTitle : _pillTitle)}, largura do botão {Button().ActualWidth:0}");

            // another one arrives: counted, and this one stays
            var other = new Notice(id++, "Outlook", "", "Reunião", "Amanhã às 15h", DateTime.Now, null, false);
            OnNotice(other);
            await Task.Delay(300);
            await Shot($"{scene}-2-mais-uma");
            Check($"{scene}: a outra espera", ReferenceEquals(_noticeShown, mail) && _noticeQueue.Count == 1);

            // opened (what the mouse resting on it does), and back
            SetNoticeCardOpen(true);
            await Task.Delay(600);
            await Shot($"{scene}-3-texto-todo");
            var shape = full ? (FrameworkElement)_noticePanel : _noticePill;
            double bottom = shape.TranslatePoint(new Point(0, shape.ActualHeight), this).Y;
            Check($"{scene}: aberta, cabe na janela ({bottom:0} de {ActualHeight:0})", bottom <= ActualHeight);
            SetNoticeCardOpen(false);
            if (full) AnimateIslandSize(TargetSize(IslandState.Compact), bigMove: false);
            await Task.Delay(500);

            if (mayCopy)
            {
                _noticeOpenedForTest = null;
                var button = Button();
                double wide = button.ActualWidth;
                button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonDownEvent });
                Check($"{scene}: apertar o botão não pega o cartão", !_noticePill.IsMouseCaptured && !_noticePanel.IsMouseCaptured);
                await FilmAsync(folder, $"{scene}-copia", 1700, () => TestUp(button), at =>
                {
                    if (at is > 500 and < 520) Note($"       {at:0} ms: luz {FocusLight.Visibility} {FocusLight.Opacity:0.00} {_focusLightColor}");
                });
                Check($"{scene}: copiado, sem abrir o app", Clipboard.GetText() == "482913" && _noticeOpenedForTest == null);
                Check($"{scene}: \"Copiado\" ({Label(button)}), largura {wide:0} → {button.ActualWidth:0}", Label(button) == Loc.T("notif.code.copied"));
                Check($"{scene}: fora dos Copiados", _clip.Items.All(c => c.Text != "482913"));
                await Task.Delay(500);
                Check($"{scene}: a próxima entrou, sem botão e com o tempo normal", ReferenceEquals(_noticeShown, other) && _noticeCode == null
                    && _pillCodeSlot.Visibility == Visibility.Collapsed && NoticeStays == NoticeSeconds);
                await Shot($"{scene}-4-proxima");
            }
            await Rest();
            if (mayCopy)
            {
                // alone: copied, it goes away and leaves nothing behind
                OnNotice(Mail());
                await Task.Delay(900);
                await FilmAsync(folder, $"{scene}-copia-sozinha", 2600, () => TestUp(Button()));
                Check($"{scene}: copiado, saiu sozinha ({FocusLight.Visibility})", _noticeShown == null && _noticePill.Visibility == Visibility.Collapsed && FocusLight.Visibility == Visibility.Collapsed);
            }
            if (!full) Check($"{scene}: no fim, a ilha como antes ({IslandNow()})", IslandNow() == was);
        }
        _hiddenForFullscreen = false;
        ApplyFullscreenHide();
        S.Place = IslandPlace.Top;
        ApplySettings();
        _forcedState = null;
        _media.Fake("", "", false);
        UpdateState();
        await Task.Delay(1500);

        // how long: with a code 15 s, any other 5 s; the mouse passing over it doesn't take the time it had
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timed = Mail();
        OnNotice(timed);
        var left = _pillUntil;
        Check("o mouse não encurta o tempo do código", KeepNotice(left, PillKeepSeconds) == left);
        while (ReferenceEquals(_noticeShown, timed) && clock.Elapsed.TotalSeconds < 20) await Task.Delay(50);
        Check($"com código ficou {clock.Elapsed.TotalSeconds:0.0} s", clock.Elapsed.TotalSeconds is > 14.5 and < 16.5);
        await Task.Delay(600);
        clock.Restart();
        var plain = new Notice(id++, "Outlook", "", "Reunião", "Amanhã às 15h", DateTime.Now, null, false);
        OnNotice(plain);
        while (ReferenceEquals(_noticeShown, plain) && clock.Elapsed.TotalSeconds < 20) await Task.Delay(50);
        Check($"sem código ficou {clock.Elapsed.TotalSeconds:0.0} s", clock.Elapsed.TotalSeconds is > 4.5 and < 6.5);

        // the bell's list
        static System.Collections.Generic.IEnumerable<DependencyObject> All(DependencyObject o) =>
            Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Select(i => VisualTreeHelper.GetChild(o, i)).SelectMany(c => All(c).Prepend(c));
        _notices.History.Clear();
        _notices.AddLocal(plain);
        _notices.AddLocal(Mail());
        _forcedState = IslandState.Expanded;
        UpdateState();
        await Task.Delay(700);
        TestUp(_bell);
        await Task.Delay(1500);
        await Shot("lista-1");
        var inList = All(_subPage).OfType<TextBlock>().Where(t => t.Text == "482 913" && t.Parent is StackPanel { Parent: Border }).ToList();
        Check($"lista: um botão só ({inList.Count})", inList.Count == 1);
        if (mayCopy && inList.Count == 1)
        {
            Clipboard.Clear();
            _noticeOpenedForTest = null;
            TestUp((Border)((StackPanel)inList[0].Parent).Parent);
            await Task.Delay(300);
            await Shot("lista-2-copiado");
            Check("lista: copiado, sem abrir o app", Clipboard.GetText() == "482913" && _noticeOpenedForTest == null);
            await Task.Delay(1600);
            Check("lista: o botão volta ao código", inList[0].Text == "482 913");
        }
        if (mayCopy)
        {
            if (before.Length > 0) ScreenContext.SetClipboardPrivately(before);
            else Clipboard.Clear();
        }
        Note($"falhas: {fails}");
    }
}
#endif
