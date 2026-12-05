using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// 3.0, Claude working at the top: an orange ring with the steps (3 / 7) and the eyes inside, the project, time and
/// what it's doing beside it, and your request under it (the four phases go: the ring shows the progress).
/// The right side (the last edit, or a permission to answer) stays as it was. On a side nothing changes.
/// </summary>
public partial class MainWindow
{
    private Grid? _claudeRing;
    private Path? _claudeRingArc;
    private TextBlock? _claudeRingSteps, _claudePrompt;
    private StackPanel? _claudeBottom;
    // what Claude is doing, line by line like the lyrics: the newest bright, the ones before fading out above it
    private StackPanel? _claudeTrail;
    private string _claudeTrailShown = "";
    private const int TrailLines = 3;

    private void UpdateClaudeRing(ClaudeSession c)
    {
        var left = (StackPanel)ClaudeActive.Children[0];
        if (_claudeRing == null)
        {
            _claudeRing = new Grid { Width = 100, Height = 100, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            _claudeRing.Children.Add(new Ellipse { Width = 92, Height = 92, Stroke = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)), StrokeThickness = 7 });
            _claudeRingArc = new Path { Width = 100, Height = 100, StrokeThickness = 7, Stroke = new SolidColorBrush(ClaudeColor), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Effect = new DropShadowEffect { Color = ClaudeColor, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.6 } };
            _claudeRing.Children.Add(_claudeRingArc);
            var face = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var eyes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            for (int i = 0; i < 2; i++)
                eyes.Children.Add(new Rectangle { Width = 8, Height = 13, RadiusX = 4, RadiusY = 4, Fill = new SolidColorBrush(ClaudeColor), Margin = new Thickness(4, 0, 4, 0) });
            face.Children.Add(eyes);
            _claudeRingSteps = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
            face.Children.Add(_claudeRingSteps);
            _claudeRing.Children.Add(face);
            ClaudeActive.Children.Add(_claudeRing);

            _claudePrompt = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 255, 255, 255)), TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 34, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
            // the request right under the time; the lines of what it's doing fill the room down to "Abrir no Claude"
            _claudePrompt.Margin = new Thickness(0, 6, 0, 0);
            left.Children.Add(_claudePrompt);
            _claudeBottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
            Grid.SetColumnSpan(_claudeBottom, 2); // (the whole width: the right-side cards end above it)
            ClaudeActive.Children.Add(_claudeBottom);
            _claudeTrail = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 10, 42), IsHitTestVisible = false
            };
            ClaudeActive.Children.Add(_claudeTrail);
        }

        // ring on the left, the texts beside it, the request and "Abrir" under it; the phases' row goes (3.0: on a side too)
        _claudeRing.Visibility = _claudeBottom!.Visibility = Visibility.Visible;
        ClaudeSteps.Visibility = Visibility.Collapsed;
        ClaudeActive.RowDefinitions[1].Height = new GridLength(0);
        left.Margin = new Thickness(112, 2, 10, 0);
        if (ClaudeOpenButton.Parent != _claudeBottom)
        {
            ((Panel)ClaudeOpenButton.Parent).Children.Remove(ClaudeOpenButton);
            _claudeBottom.Children.Add(ClaudeOpenButton);
        }
        ClaudeStatus.TextWrapping = TextWrapping.Wrap;
        ClaudeStatus.MaxHeight = 32;

        double share = c.StepCount > 0 ? Math.Clamp((double)c.StepIndex / c.StepCount, 0, 1) : c.Phase switch
        {
            ClaudePhase.Reading or ClaudePhase.Running => 0.25,
            ClaudePhase.Editing => 0.5,
            ClaudePhase.Testing => 0.75,
            ClaudePhase.Done => 1,
            _ => 0.08
        };
        _claudeRingArc!.Data = ArcGeometry(50, 42.5, share);
        _claudeRingSteps!.Text = c.StepCount > 0 ? $"{c.StepIndex} / {c.StepCount}" : "";
        _claudeRingSteps.Visibility = c.StepCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _claudePrompt!.Text = c.Prompt.Length > 0 ? $"“{c.Prompt.ReplaceLineEndings(" ").Trim()}”" : "";
        _claudePrompt.Visibility = c.Prompt.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClaudeOpenButton.Margin = new Thickness(0);
        UpdateClaudeTrail(c);
    }

    /// <summary>The last steps as lines going up, like the lyrics: a new step slides in at the bottom, bright; the ones before dim above it.</summary>
    private void UpdateClaudeTrail(ClaudeSession c)
    {
        if (_claudeTrail == null) return;
        // the whole width when no card (last edit, permission) takes the right side
        bool cardRight = ClaudeFileCard.Visibility == Visibility.Visible || ClaudeAskCard.Visibility == Visibility.Visible;
        Grid.SetColumnSpan(_claudeTrail, cardRight ? 1 : 2);
        var steps = c.Trail.Count > TrailLines ? c.Trail.GetRange(c.Trail.Count - TrailLines, TrailLines) : c.Trail;
        string key = string.Join("\n", steps);
        if (key == _claudeTrailShown) return;
        bool grew = steps.Count > 0 && !_claudeTrailShown.EndsWith(steps[^1].ToString(), StringComparison.Ordinal);
        _claudeTrailShown = key;
        _claudeTrail.Children.Clear();
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            bool now = i == steps.Count - 1;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, now ? 3 : 1, 0, 0) };
            line.Children.Add(new TextBlock
            {
                Text = TrailGlyph(s), FontFamily = (FontFamily)FindResource("IconFont"), FontSize = now ? 12 : 10.5, Width = 18,
                Foreground = new SolidColorBrush(ClaudeColor) { Opacity = now ? 1 : 0.55 }, VerticalAlignment = VerticalAlignment.Center
            });
            line.Children.Add(new TextBlock
            {
                Text = TrailText(s), FontSize = now ? 13.5 : 12, FontWeight = now ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(now ? (byte)0xFF : (byte)0x66, 255, 255, 255)),
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            });
            _claudeTrail.Children.Add(line);
            if (now && grew) SlideIn(line);
        }
        Dispatcher.BeginInvoke(FitClaudeTrail, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Only whole lines: the oldest go while the lines would reach the ring or the texts above them (a smaller island,
    /// a two-line request), so none shows cut at the top.</summary>
    private void FitClaudeTrail()
    {
        if (_claudeTrail == null || _claudeRing == null || !_claudeTrail.IsVisible) return;
        // (the texts' panel stretches down the whole row: what counts is where its last visible text ends)
        double above = _claudeRing.TranslatePoint(new Point(0, _claudeRing.ActualHeight), ClaudeActive).Y;
        foreach (FrameworkElement el in ((Panel)ClaudeActive.Children[0]).Children)
            if (el.IsVisible) above = Math.Max(above, el.TranslatePoint(new Point(0, el.ActualHeight), ClaudeActive).Y);
        above += 6;
        while (_claudeTrail.Children.Count > 1)
        {
            _claudeTrail.UpdateLayout();
            if (_claudeTrail.TranslatePoint(new Point(0, 0), ClaudeActive).Y >= above) break;
            _claudeTrail.Children.RemoveAt(0);
        }
    }

    private static string TrailGlyph(ClaudeTrail s) => s.Search ? "" : s.Phase switch
    {
        ClaudePhase.Editing => "",
        ClaudePhase.Testing => "",
        ClaudePhase.Running => "",
        ClaudePhase.Thinking => "",
        _ => ""
    };

    private static string TrailText(ClaudeTrail s) => Loc.F(s.Search ? "claude.trail.search" : s.Phase switch
    {
        ClaudePhase.Editing => "claude.trail.edit",
        ClaudePhase.Testing => "claude.trail.test",
        ClaudePhase.Running => "claude.trail.run",
        _ => "claude.trail.read"
    }, s.Detail);
}
