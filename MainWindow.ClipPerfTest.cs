#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// How long Copiados takes to open (NOTCHY_CLIPPERFTEST, ~20 s), with the history kept on this PC: only times are written,
/// nothing of what was copied, and no picture is taken of it.
/// </summary>
public partial class MainWindow
{
    private async Task ClipPerfTestAsync(string folder)
    {
        string log = Path.Combine(folder, "copiados.txt");
        void Say(string s) => File.AppendAllText(log, s + Environment.NewLine);
        _clip.DontSave = true;
        _forcedState = IslandState.Expanded;
        UpdateState();
        SelectTab(Tab.Home, false);
        await Task.Delay(2500);
        Say($"{_clip.Items.Count} itens, {_clip.Items.Count(x => x.Kind == ClipKind.Image)} imagens");

        // the click, until the screen has it, and the longest the island stood still in the next 900 ms
        async Task Time(string what, Action act)
        {
            var gaps = new List<double>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double last = 0;
            void Frame(object? s, EventArgs e)
            {
                double at = clock.Elapsed.TotalMilliseconds;
                if (at - last > 0.5) gaps.Add(at - last);
                last = at;
            }
            CompositionTarget.Rendering += Frame;
            act();
            double click = clock.Elapsed.TotalMilliseconds;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            double shown = clock.Elapsed.TotalMilliseconds;
            await Task.Delay(900);
            CompositionTarget.Rendering -= Frame;
            Say($"{what}: clique {click:0} ms, até a tela {shown:0} ms, maior parada {gaps.DefaultIfEmpty().Max():0} ms, {_clipRows.Count} linhas");
        }
        await Time("1ª abertura", () => SelectTab(Tab.Clip, true));
        for (int i = 2; i <= 4; i++)
        {
            SelectTab(Tab.Home, true);
            await Task.Delay(700);
            await Time($"{i}ª abertura", () => SelectTab(Tab.Clip, true));
        }
        await Time("filtro Imagens", () => { _clipFilter = ClipKind.Image; RenderClip(); });
        await Time("filtro Tudo", () => { _clipFilter = null; RenderClip(); });
        await Time("busca: 1 letra", () => _clipBox.Text = "a");
        await Time("busca: limpa", () => _clipBox.Text = "");
        await Time("chega uma cópia", () => _clip.Add(new ClipItem { Kind = ClipKind.Text, Text = "cópia de teste " + Guid.NewGuid(), App = "Teste" }));
    }
}
#endif
