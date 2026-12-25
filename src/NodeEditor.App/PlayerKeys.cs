using Avalonia.Controls;
using Avalonia.Input;
using NodeEditor.Presentation;
using NodeEditor.Presentation.Playback;

namespace NodeEditor.App;

/// <summary>
/// The media keys of the player, shared by the main window (when the picture has the keyboard) and the separate preview window (always).
/// Space/K play, J/L ten seconds, arrows one second (Shift ten, Ctrl one frame), comma/period one frame, 0/Home start, End end, 1-9 jump to 10-90 %,
/// Up/Down volume, M mute, F full screen, Ctrl+C copies the time (Ctrl+Shift+C as a timecode).
/// </summary>
internal static class PlayerKeys
{
    public static async Task<bool> HandleAsync(PreviewViewModel p, KeyEventArgs e, TopLevel top, Action fullScreen)
    {
        if (e.Handled || !p.HasMedia) return false;
        var m = e.KeyModifiers;
        var plain = m == KeyModifiers.None;
        async Task Copy(PreviewViewModel.TimeCopy kind) { if (top.Clipboard is { } clip) await clip.SetTextAsync(p.TimeText(kind)); }

        switch (e.Key)
        {
            case Key.Space or Key.K when plain: await p.TogglePlayAsync(); break;
            case Key.J when plain: await p.SeekByAsync(-10); break;
            case Key.L when plain: await p.SeekByAsync(10); break;
            case Key.Left when plain: await p.SeekByAsync(-1); break;
            case Key.Right when plain: await p.SeekByAsync(1); break;
            case Key.Left when m == KeyModifiers.Shift: await p.SeekByAsync(-10); break;
            case Key.Right when m == KeyModifiers.Shift: await p.SeekByAsync(10); break;
            case Key.Left when m == KeyModifiers.Control: await p.StepAsync(-1); break;
            case Key.Right when m == KeyModifiers.Control: await p.StepAsync(1); break;
            case Key.OemComma when plain: await p.StepAsync(-1); break;
            case Key.OemPeriod when plain: await p.StepAsync(1); break;
            case Key.D0 or Key.NumPad0 or Key.Home when plain: await p.SeekAsync(0); break;
            case Key.End when plain: await p.SeekToEndAsync(); break;
            case Key.Up when plain: p.AdjustVolume(5); break;
            case Key.Down when plain: p.AdjustVolume(-5); break;
            case Key.M when plain: p.Muted = !p.Muted; break;
            case Key.F when plain: fullScreen(); break;
            case Key.C when m == KeyModifiers.Control: await Copy(PreviewViewModel.TimeCopy.Seconds); break;
            case Key.C when m == (KeyModifiers.Control | KeyModifiers.Shift): await Copy(PreviewViewModel.TimeCopy.Timecode); break;
            case >= Key.D1 and <= Key.D9 when plain: await p.SeekFractionAsync((e.Key - Key.D0) / 10.0); break;
            case >= Key.NumPad1 and <= Key.NumPad9 when plain: await p.SeekFractionAsync((e.Key - Key.NumPad0) / 10.0); break;
            default: return false;
        }
        e.Handled = true;
        return true;
    }
}
