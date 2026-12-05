#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>Snapshot tests: what's drawn in a widget (texts, pictures, buttons) and where they run into each other.</summary>
public partial class MainWindow
{
    /// <summary>The header while edit mode comes and goes, a picture every ~30 ms, stacked in one image per direction.</summary>
    private async System.Threading.Tasks.Task HeaderFramesAsync(string folder, string name, Action start, int frames = 26)
    {
        var header = (FrameworkElement)((FrameworkElement)MoreButton.Parent).Parent;
        double w = header.ActualWidth, h = header.ActualHeight + 8;
        var shots = new List<(System.Windows.Media.Imaging.RenderTargetBitmap pic, double ms)>();
        var t0 = DateTime.Now;
        start();
        for (int i = 0; i < frames; i++)
        {
            await System.Threading.Tasks.Task.Delay(30);
            var pic = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w * 2, (int)h * 2, 192, 192, PixelFormats.Pbgra32);
            pic.Render(header);
            shots.Add((pic, (DateTime.Now - t0).TotalMilliseconds));
        }
        var sheet = new DrawingVisual();
        using (var dc = sheet.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x1A, 0x40)), null, new Rect(0, 0, w + 60, h * shots.Count));
            for (int i = 0; i < shots.Count; i++)
            {
                dc.DrawText(new FormattedText($"{shots[i].ms:0}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Brushes.White, 1), new Point(4, i * h + 8));
                dc.DrawImage(shots[i].pic, new Rect(60, i * h, w, h));
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), 0.5), new Point(0, i * h), new Point(w + 60, i * h));
            }
        }
        var all = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w + 60) * 2, (int)(h * shots.Count) * 2, 192, 192, PixelFormats.Pbgra32);
        all.Render(sheet);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(all));
        using var file = System.IO.File.Create(System.IO.Path.Combine(folder, name + ".png"));
        png.Save(file);
    }

    /// <summary>
    /// Self-check of pure logic (no screen): the widgets' packing on random lists — every one placed, inside the grid,
    /// none on another, no empty page — and the Monitor's names. Returns what failed.
    /// </summary>
    private static List<string> SelfCheck()
    {
        var fails = new List<string>();
        var rnd = new Random(7);
        for (int t = 0; t < 2000; t++)
        {
            var list = Enumerable.Range(0, rnd.Next(1, 16)).Select(i =>
            {
                var (w, h) = WidgetSizes[rnd.Next(WidgetSizes.Length)];
                return new WidgetSpec { Id = "w" + i, W = w, H = h };
            }).ToList();
            var at = PackWidgets(list, out int pages);
            string what = string.Join(" ", list.Select(x => $"{x.W}x{x.H}"));
            if (at.Count != list.Count) { fails.Add($"encaixe: {at.Count} de {list.Count} postos ({what})"); continue; }
            var used = new HashSet<(int, int, int)>();
            for (int i = 0; i < list.Count; i++)
            {
                var (p, r, c) = at[i];
                if (p < 0 || p >= pages || r < 0 || c < 0 || r + list[i].H > WRows || c + list[i].W > WCols) fails.Add($"encaixe: fora da grade ({what})");
                for (int y = 0; y < list[i].H; y++)
                    for (int x = 0; x < list[i].W; x++)
                        if (!used.Add((p, r + y, c + x))) fails.Add($"encaixe: um por cima do outro ({what})");
            }
            if (at.Select(a => a.page).Distinct().Count() != pages) fails.Add($"encaixe: página vazia ({what})");
        }
        void Eq(string what, object? got, object? want) { if (!Equals(got, want)) fails.Add($"{what}: “{got}”, esperado “{want}”"); }
        Eq("nome da CPU", SystemMonitor.Tidy("AMD Ryzen 9 5900X 12-Core Processor"), "AMD Ryzen 9 5900X");
        Eq("nome da CPU Intel", SystemMonitor.Tidy("Intel(R) Core(TM) i7-12700K CPU @ 3.60GHz"), "Intel Core i7-12700K");
        Eq("nome curto da CPU", SystemMonitor.Short("Intel Core i7-12700K"), "i7-12700K");
        Eq("nome curto da GPU", SystemMonitor.Short("NVIDIA GeForce RTX 5070 Ti"), "RTX 5070 Ti");
        Eq("ordem dos núcleos", SystemMonitor.CoreOrder("1,3"), 1003);
        Eq("ordem do total", SystemMonitor.CoreOrder("_Total"), int.MaxValue);
        Eq("tipo de motor da GPU", SystemMonitor.EngineKind("pid_10960_luid_0x00000000_0x0001148D_phys_0_eng_0_engtype_3D"), "luid_0x00000000_0x0001148D3D");
        // the Copiados search
        int R(string text, string q) => ClipSearch.Rank(ClipSearch.Fold(text), ClipSearch.Words(q));
        const string phonk = "I Pretended to be a NOOB in JUMP TO STEAL PHONKS";
        Eq("busca: palavras soltas (o exemplo)", R(phonk, "I jump") >= 0, true);
        Eq("busca: fora de ordem", R(phonk, "phonks noob") >= 0, true);
        Eq("busca: começo de palavra", R(phonk, "jum"), 0);
        Eq("busca: sem acento", R("Configuração da ação", "acao configuracao") >= 0, true);
        Eq("busca: acento na busca", R("acao", "ação"), 0);
        Eq("busca: erro de digitação não acha", R(phonk, "jmup"), -1);
        Eq("busca: palavra que não está", R(phonk, "I jump banana"), -1);
        Eq("busca: junto e na ordem vem primeiro", R(phonk, "jump to") < R(phonk, "to jump"), true);
        Eq("busca: vazio mostra tudo", R(phonk, "  "), 0);
        Eq("destaque: \"I\" só a palavra I", string.Join(",", ClipSearch.Spans(ClipSearch.Fold(phonk), ClipSearch.Words("I jump"))), "(0, 1),(28, 4)");
        Eq("destaque: onde estão as palavras", string.Join(",", ClipSearch.Spans(ClipSearch.Fold(phonk), ClipSearch.Words("jump steal"))), "(28, 4),(36, 5)");

        // Logitech: the battery answers, read
        Eq("logitech 1004: 75%, na bateria", HidBattery.LogiParse(0x1004, 75, 4, 0), ((int, bool)?)(75, false));
        Eq("logitech 1004: carregando", HidBattery.LogiParse(0x1004, 40, 4, 1), ((int, bool)?)(40, true));
        Eq("logitech 1004: só o nível (bom)", HidBattery.LogiParse(0x1004, 0, 4, 0), ((int, bool)?)(60, false));
        Eq("logitech 1000: 50%, cheio na tomada", HidBattery.LogiParse(0x1000, 50, 30, 3), ((int, bool)?)(50, true));
        Eq("logitech 1000: sem número", HidBattery.LogiParse(0x1000, 0, 0, 0), ((int, bool)?)null);
        Eq("logitech 1001: 3811 mV", HidBattery.LogiParse(0x1001, 0x0E, 0xE3, 0x00), ((int, bool)?)(50, false));
        Eq("logitech 1001: carregando", HidBattery.LogiParse(0x1001, 0x10, 0x5A, 0x80), ((int, bool)?)(100, true));
        Eq("voltagem: no meio da curva", HidBattery.LipoPercent(3794), 45);
        Eq("voltagem: vazia", HidBattery.LipoPercent(3400), 0);
        Eq("tipo logitech: mouse", HidBattery.LogiKind(3), DeviceKind.Mouse);
        Eq("tipo logitech: teclado", HidBattery.LogiKind(0), DeviceKind.Keyboard);
        Eq("tipo logitech: headset", HidBattery.LogiKind(8), DeviceKind.Headset);
        Eq("bluetooth: MX Master é mouse", BluetoothAudioService.PeripheralKind("MX Master 3S"), DeviceKind.Mouse);
        Eq("bluetooth: MX Keys é teclado", BluetoothAudioService.PeripheralKind("MX Keys Mini"), DeviceKind.Keyboard);
        Eq("bluetooth: K380 é teclado", BluetoothAudioService.PeripheralKind("Keyboard K380"), DeviceKind.Keyboard);
        Eq("bluetooth: M650 é mouse", BluetoothAudioService.PeripheralKind("Signature M650"), DeviceKind.Mouse);

        // a damaged file is kept aside, and reading says so
        string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"notchy-selfcheck-{Guid.NewGuid():N}.json");
        System.IO.File.WriteAllText(tmp, "{ isto não é json");
        bool read = SafeFile.TryRead(tmp, out List<string>? none);
        var kept = System.IO.Directory.GetFiles(System.IO.Path.GetTempPath(), System.IO.Path.GetFileName(tmp) + ".bad-*");
        Eq("arquivo estragado: a leitura avisa", read, false);
        Eq("arquivo estragado: nada lido", none == null, true);
        Eq("arquivo estragado: guardado à parte", kept.Length, 1);
        Eq("arquivo que não existe: sem erro", SafeFile.TryRead(tmp + ".nada", out List<string>? _), true);
        foreach (var f in kept.Append(tmp)) System.IO.File.Delete(f);
        return fails.Distinct().ToList();
    }

    /// <summary>Pictures of elements as they are now (drawn through a brush, so where they sit doesn't matter), side by side in rows, one image.</summary>
    private static void SaveSheet(string folder, string name, List<(string label, System.Windows.Media.Imaging.BitmapSource pic)> items, int perRow = 5)
    {
        double cellW = items.Max(i => i.pic.Width) + 16, cellH = items.Max(i => i.pic.Height) + 26;
        int rows = (items.Count + perRow - 1) / perRow;
        var sheet = new DrawingVisual();
        using (var dc = sheet.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x1A, 0x40)), null, new Rect(0, 0, cellW * perRow, cellH * rows));
            for (int i = 0; i < items.Count; i++)
            {
                double x = i % perRow * cellW + 8, y = i / perRow * cellH + 4;
                dc.DrawText(new FormattedText(items[i].label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Brushes.White, 1), new Point(x, y));
                dc.DrawImage(items[i].pic, new Rect(x, y + 16, items[i].pic.Width, items[i].pic.Height));
            }
        }
        var all = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(cellW * perRow * 2), (int)(cellH * rows * 2), 192, 192, PixelFormats.Pbgra32);
        all.Render(sheet);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(all));
        using var file = System.IO.File.Create(System.IO.Path.Combine(folder, name + ".png"));
        png.Save(file);
    }

    private static System.Windows.Media.Imaging.BitmapSource Snap(FrameworkElement el)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        var pic = new System.Windows.Media.Imaging.RenderTargetBitmap((int)el.ActualWidth * 2, (int)el.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        pic.Render(v);
        pic.Freeze();
        return pic;
    }

    private List<string> OverlapsIn(HomeCard c)
    {
        var pieces = new List<(string name, Rect r)>();
        void Walk(DependencyObject o, double op)
        {
            if (o is UIElement u)
            {
                if (!u.IsVisible) return;
                op *= u.Opacity;
                if (op < 0.35) return;
            }
            if (o is FrameworkElement fe && (fe is TextBlock || fe is Image || fe == HomeMusicArt || fe is Border { Cursor: { } } b && b.Cursor == Cursors.Hand))
            {
                var r = fe.TransformToAncestor(c.Card).TransformBounds(new Rect(fe.RenderSize));
                if (fe is TextBlock t)
                {
                    if (string.IsNullOrWhiteSpace(t.Text)) return;
                    // the ink, not the slot: as wide as the text (or less, trimmed), placed by its alignment
                    double inkW = Math.Min(r.Width, t.DesiredSize.Width - t.Margin.Left - t.Margin.Right);
                    double inkH = Math.Min(r.Height, t.DesiredSize.Height - t.Margin.Top - t.Margin.Bottom);
                    double x = t.TextAlignment switch { TextAlignment.Right => r.Right - inkW, TextAlignment.Center => r.Left + (r.Width - inkW) / 2, _ => r.Left };
                    r = new Rect(x, r.Top, Math.Max(0, inkW), Math.Max(0, inkH));
                }
                if (r.Width > 1 && r.Height > 1) pieces.Add((NameOf(fe), r));
                return;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i), op);
        }
        foreach (UIElement child in c.Body.Children) Walk(child, 1);

        var found = new List<string>();
        // Música: the progress bar is a piece too, with room under the cover
        if (c.Id == "music" && _wExtra.TryGetValue("music", out var extra) && extra.IsVisible && extra.Children.Count > 0 && extra.Children[0] is FrameworkElement bar)
        {
            var br = bar.TransformToAncestor(c.Card).TransformBounds(new Rect(bar.RenderSize));
            pieces.Add(("barra", br));
            var art = HomeMusicArt.TransformToAncestor(c.Card).TransformBounds(new Rect(HomeMusicArt.RenderSize));
            if (br.Top - art.Bottom < 8 && br.Top > art.Top) found.Add($"barra a {br.Top - art.Bottom:0} px da capa");
        }
        var inside = new Rect(0, 0, c.Card.ActualWidth, c.Card.ActualHeight);
        inside.Inflate(-3, -3);
        for (int i = 0; i < pieces.Count; i++)
        {
            var (n1, r1) = pieces[i];
            var cut = Rect.Intersect(r1, inside);
            if (cut.IsEmpty || cut.Width * cut.Height < r1.Width * r1.Height - 4) found.Add($"{n1} sai do widget");
            for (int j = i + 1; j < pieces.Count; j++)
            {
                var both = Rect.Intersect(r1, pieces[j].r);
                if (!both.IsEmpty && both.Width > 1 && both.Height > 1) found.Add($"{n1} × {pieces[j].name}");
            }
        }
        return found;

        static string NameOf(FrameworkElement fe) =>
            fe.Name.Length > 0 ? fe.Name
            : fe is TextBlock t ? "\"" + (t.Text.Length > 14 ? t.Text[..14] : t.Text) + "\""
            : fe is Border { Child: TextBlock bt } ? "[" + (bt.Text.Length > 10 ? bt.Text[..10] : bt.Text) + "]"
            : fe.GetType().Name;
    }
}
#endif
