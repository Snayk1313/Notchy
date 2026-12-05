#if DEBUG
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// Test: which properties change while the island sits still (NOTCHY_IDLEWATCH). Every change makes WPF redraw the
/// whole transparent window, so at rest there should be none - or only what really moves.
/// </summary>
public partial class MainWindow
{
    private async System.Threading.Tasks.Task IdleWatchAsync(string folder)
    {
        await System.Threading.Tasks.Task.Delay(9000);
        var counts = new Dictionary<string, int>();
        var hooks = new List<(DependencyPropertyDescriptor d, DependencyObject o, EventHandler h)>();
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);

        void Hook(DependencyObject o, string path, int depth)
        {
            if (depth > 80 || !seen.Add(o) || o is Freezable { IsFrozen: true }) return;
            var locals = new List<LocalValueEntry>();
            var e = o.GetLocalValueEnumerator();
            while (e.MoveNext()) locals.Add(e.Current);
            foreach (var lv in locals)
            {
                if (lv.Property.ReadOnly || DependencyPropertyDescriptor.FromProperty(lv.Property, o.GetType()) is not { } d) continue;
                string key = $"{path}.{lv.Property.Name}";
                EventHandler h = (_, _) => counts[key] = counts.GetValueOrDefault(key) + 1;
                d.AddValueChanged(o, h);
                hooks.Add((d, o, h));
                if (lv.Value is DependencyObject child and not Visual) Hook(child, key, depth + 1);
            }
            if (o is not Visual) return;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                Hook(c, path + "/" + (c is FrameworkElement { Name: not "" } fe ? fe.Name : c.GetType().Name), depth + 1);
            }
        }

        Hook(this, "W", 0);
        string state = $"estado={_state}/{_compactMode} vsync={_vsync} música={_media.HasSession}/{_media.IsPlaying} ganchos={hooks.Count}";
        await System.Threading.Tasks.Task.Delay(3000);
        foreach (var (d, o, h) in hooks) d.RemoveValueChanged(o, h);
        var lines = counts.OrderByDescending(kv => kv.Value).Take(60).Select(kv => $"{kv.Value,4}  {kv.Key}");
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "idlewatch.txt"), state + "\n" + string.Join("\n", lines));
    }
}
#endif
