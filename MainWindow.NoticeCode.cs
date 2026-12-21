using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// A notification with an access code (<see cref="NoticeCode"/>): a button beside its text copies it, in the pill under
/// the island, in the full-screen card and in the bell's list. The pill stays longer, and the island flashes green once copied.
/// </summary>
public partial class MainWindow
{
    private const double CodeSeconds = 15, CodeCopiedMs = 1200;
    private const double CodeBodyLines = 4; // (narrower beside the button, so taller: more lines would run off the window on a side)
    private static readonly Thickness PillCodeRest = new(8, 0, 0, 0), CardCodeRest = new(0, 4, 44, 0);
    private static readonly Brush CodeDoneInk = new SolidColorBrush(Color.FromRgb(0x0E, 0x24, 0x14));

    private Border _pillCodeSlot = null!, _cardCodeSlot = null!;
    /// <summary>The code in the notification on screen (null: it has none).</summary>
    private string? _noticeCode;

    private double NoticeStays => _noticeCode != null ? CodeSeconds : NoticeSeconds;
    /// <summary>The card's text leaves room for the ✕, or for the button, which already does.</summary>
    private Thickness NoticeTextsRest => new(0, 4, _noticeCode != null ? 8 : 44, 0);

    /// <summary>The mouse on it holds it a little longer; one with a code never loses the time it still had.</summary>
    private DateTime KeepNotice(DateTime until, double seconds)
    {
        var keep = DateTime.UtcNow.AddSeconds(seconds);
        return _noticeCode != null && until > keep ? until : keep;
    }

    private void ShowNoticeCode(Notice n)
    {
        _noticeCode = n.Local == null ? NoticeCode.Find(n.Title, n.Body) : null;
        foreach (var slot in new[] { _pillCodeSlot, _cardCodeSlot })
        {
            slot.Child = _noticeCode == null ? null : NoticeCodeButton(_noticeCode, () => NoticeCodeCopied(n));
            slot.Visibility = _noticeCode == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>"482 913": a click copies it (kept out of Copiados and Win+V) and it says "Copiado", in green, for a moment.</summary>
    private Border NoticeCodeButton(string code, Action? copied = null)
    {
        Border button = null!;
        bool done = false;
        button = ListPill(Glyph(0xE8C8), NoticeCode.Spaced(code), false, async () =>
        {
            if (done || !ScreenContext.SetClipboardPrivately(code)) return;
            done = true;
            var parts = ((StackPanel)button.Child).Children;
            var (icon, label) = ((TextBlock)parts[0], (TextBlock)parts[1]);
            var (ink, back) = (label.Foreground, button.Background);
            button.MinWidth = button.ActualWidth; // (the text beside it doesn't move)
            icon.Text = Glyph(0xE73E);
            label.Text = Loc.T("notif.code.copied");
            icon.Foreground = label.Foreground = CodeDoneInk;
            button.Background = new SolidColorBrush(DoneGreen);
            if (copied != null)
            {
                copied();
                return; // (it goes away saying "Copiado")
            }
            await Task.Delay(1500);
            icon.Text = Glyph(0xE8C8);
            label.Text = NoticeCode.Spaced(code);
            icon.Foreground = label.Foreground = ink;
            button.Background = back;
            done = false;
        });
        ((StackPanel)button.Child).HorizontalAlignment = HorizontalAlignment.Center;
        button.ToolTip = Loc.T("notif.code.tip");
        button.MouseLeftButtonDown += (_, e) => e.Handled = true; // (the card under it would take it as a click or a drag)
        return button;
    }

    /// <summary>Copied: the island's outline flashes green and the notification goes away, unless another one took its place.</summary>
    private async void NoticeCodeCopied(Notice n)
    {
        _noticeAccent = DoneGreen;
        _noticeFlashAt = AnimNow;
        await Task.Delay((int)CodeCopiedMs);
        if (ReferenceEquals(_noticeShown, n) && !_noticeSwiping) DismissNotice();
    }
}
