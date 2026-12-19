#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// Every scroll bar of the app (NOTCHY_BARSTEST): nothing lies over its thumb, dragging it rolls the list. The lists are filled with
/// made-up rows (only drawn: no data is touched), the windows stay out of sight, and the mouse is never used.
/// </summary>
public partial class MainWindow
{
    private async Task BarsTestAsync(string folder)
    {
        string log = Path.Combine(folder, "barras.txt");
        File.WriteAllText(log, "");
        void Check(string what, bool ok, string got = "") => File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}: {got}" + Environment.NewLine);
        _shelfDontSave = true;
        _clock.DontSave = true;
        _notesDontCommit = true;
        await Task.Delay(4000); // (the hello wave first)
        Opacity = 0; // (someone is using the PC)
        _forcedState = IslandState.Expanded;
        UpdateState();
        await Task.Delay(900);

        static void Fill(Panel p)
        {
            for (int i = 0; i < 40; i++) p.Children.Add(new Border { Height = 24, Margin = new Thickness(0, 1, 0, 1), CornerRadius = new CornerRadius(8), Background = White(0x18), Child = new TextBlock { Text = "linha " + i, Foreground = Brushes.White, Margin = new Thickness(8, 3, 0, 0) } });
        }
        async Task Bar(string what, ScrollViewer sv, Window on)
        {
            sv.ScrollToTop();
            await Task.Delay(1500);
            sv.UpdateLayout();
            var bar = (ScrollBar)sv.Template.FindName("PART_VerticalScrollBar", sv);
            if (!bar.IsVisible) { Check(what, false, $"sem barra, rolável {sv.ScrollableHeight:0}, à vista {sv.IsVisible}"); return; }
            double resting = bar.Opacity;
            sv.ScrollToVerticalOffset(20);
            await Task.Delay(400);
            double shown = bar.Opacity;
            var thumb = bar.Track.Thumb;
            var hit = on.InputHitTest(thumb.TranslatePoint(new Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2), on)) as DependencyObject;
            string over = hit?.GetType().Name ?? "nada";
            while (hit != null && hit != thumb) hit = VisualTreeHelper.GetParent(hit);
            double before = sv.VerticalOffset;
            thumb.RaiseEvent(new DragDeltaEventArgs(0, 12));
            await Task.Delay(100);
            Check(what, hit == thumb && sv.VerticalOffset > before + 2 && resting < 0.05 && shown > 0.5, $"no mouse: {(hit == thumb ? "a barra" : over)}; arrastar {before:0} -> {sv.VerticalOffset:0} de {sv.ScrollableHeight:0}; aparece {resting:0.0} -> {shown:0.0}");
        }

        SelectTab(Tab.Downloads, false);
        await Task.Delay(600);
        Fill(DownloadsList);
        await Bar("Downloads", DownloadsScroll, this);
        await ShotAsync(folder, "b1_downloads", 50);

        SelectTab(Tab.Clip, false);
        await Task.Delay(600);
        Fill(_clipList);
        await Bar("Copiados", FindScroller(_clipScroller!)!, this);
        await ShotAsync(folder, "b2_copiados", 50);

        _shelf.Clear();
        string dir = Path.Combine(folder, "arquivos");
        Directory.CreateDirectory(dir);
        for (int i = 1; i <= 24; i++) { var p = Path.Combine(dir, $"arquivo {i}.txt"); File.WriteAllText(p, "x"); _shelf.Add(p); }
        RenderShelf();
        SelectTab(Tab.Shelf, false);
        await Task.Delay(900);
        await Bar("Prateleira", ShelfScroll, this);
        await ShotAsync(folder, "b3_prateleira", 50);

        SelectTab(Tab.Notes, false);
        await Task.Delay(600);
        Fill(_notesList);
        await Bar("Notas, lista", FindScroller(_notesTab)!, this);

        ShowWhatsNew();
        await Task.Delay(900);
        ToggleNewsList();
        await Bar("Novidades", _newsScroll!, this);
        await ShotAsync(folder, "b4_novidades", 50);

        SelectTab(Tab.Chat, false);
        await Task.Delay(600);
        _answerView.Visibility = Visibility.Visible;
        Fill((Panel)_answerScroll.Content);
        await Bar("Chat, resposta", _answerScroll, this);

        SelectTab(Tab.Home, false);
        OpenSubPage("teste", () => { var s = new StackPanel(); Fill(s); return Capped(s); });
        await Bar("Página com lista (saída de áudio, Spotify, dispositivos)", FindScroller(_subPage)!, this);
        OpenSubPage("teste", () => { var s = new StackPanel(); Fill(s); return Scroller(s, maxHeight: MaxSubHeight - 10); });
        await Task.Delay(700); // (the page before goes away)
        await Bar("Página alta (notificações)", FindScroller(_subPage)!, this);
        await ShotAsync(folder, "b5_notificacoes", 50);
        OpenCalendar(DateTime.Today);
        await Task.Delay(900);
        Fill((Panel)((ContentControl)FindScroller(_calScroll!)!).Content);
        await Bar("Calendário", FindScroller(_calScroll!)!, this);
        await ShotAsync(folder, "b6_calendario", 50);
        OpenSubPage("teste", CityPage); // (not OpenCityPage: it takes the keyboard)
        await Task.Delay(700);
        _citySearch?.Stop();
        _cityResults!.Children.Clear();
        Fill(_cityResults);
        _subPage.UpdateLayout();
        await Bar("Clima, cidades", FindUp<ScrollViewer>(_cityResults)!, this);
        await ShotAsync(folder, "b6_cidades", 50);

        // the alarms' own bar (lying, orange), by the same steps the mouse takes
        CloseSubPage(animate: false);
        _clock.Alarms.Clear();
        for (int i = 0; i < 9; i++) _clock.Alarms.Add(new Alarm { Hour = 7 + i, Minute = 30, Days = 0b1111111, Name = "Teste " + i });
        SelectTab(Tab.Clock, false);
        BuildAlarmCards();
        ShowClockPage(alarms: true);
        await Task.Delay(1500);
        SetAlarmHover(true);
        await Task.Delay(600);
        var at = _alarmThumb.TranslatePoint(new Point(_alarmThumb.ActualWidth / 2, 1.5), this);
        var top = InputHitTest(at) as DependencyObject;
        bool mine = false;
        for (var d = top; d != null; d = VisualTreeHelper.GetParent(d)) mine |= d == _alarmGrip;
        double x0 = _alarmScroll.HorizontalOffset;
        _alarmTarget = 0;
        await Task.Delay(900);
        double start = _alarmScroll.HorizontalOffset;
        AlarmBarTo(AlarmBarRoom / 2, 0);
        await Task.Delay(900);
        Check("Alarmes", mine && AlarmsScroll && Math.Abs(_alarmScroll.HorizontalOffset - AlarmMaxOffset / 2) < 3, $"no mouse: {(mine ? "a barra" : top?.GetType().Name ?? "nada")}; até a metade: {start:0} -> {_alarmScroll.HorizontalOffset:0} de {AlarmMaxOffset:0}");
        await ShotAsync(folder, "b7_alarmes", 50);

        var sw = new SettingsWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 100, ShowActivated = false };
        sw.Show();
        await Task.Delay(1200);
        foreach (var sv in AllOf<GlideScrollViewer>(sw).ToList())
        {
            bool page = sv.ActualWidth > 300;
            if (page) sw.ShowPage("look");
            sw.Height = 420;
            await Task.Delay(300);
            await Bar(page ? "Configurações, página" : "Configurações, lista ao lado", sv, sw);
            var root = (FrameworkElement)sw.Content;
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            picture.Render(root);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
            using var f = File.Create(Path.Combine(folder, page ? "b8_config.png" : "b9_config_lado.png"));
            png.Save(f);
        }
        // none left out: every scroller of both windows has the glowing bar
        var old = AllOf<ScrollViewer>(this).Concat(AllOf<ScrollViewer>(sw)).Where(v => v.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && v is not GlideScrollViewer && FindUp<NoteEditor>(v) == null).ToList();
        Check("nenhuma lista fora do padrão", old.Count == 0, string.Join(", ", old.Select(v => v.Name + " em " + v.TemplatedParent?.GetType().Name)));
        sw.Close();
    }

    private static T? FindUp<T>(DependencyObject? d) where T : class
    {
        for (; d != null; d = VisualTreeHelper.GetParent(d)) if (d is T t) return t;
        return null;
    }
}
#endif
