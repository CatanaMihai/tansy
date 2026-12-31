using System.Runtime.InteropServices;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Assistant;

namespace Tansy.Windows.Views;

internal static class NoteClipboard
{
    private const string CopyIcon = "\uE8C8";
    private const string DoneIcon = "\uE73E";

    // Copies the note as plain text and shows a tick on the button for a moment.
    public static async Task CopyAsync(SavedNote note, System.Windows.Controls.Button button)
    {
        try
        {
            System.Windows.Clipboard.SetText($"{note.Title}{Environment.NewLine}{Environment.NewLine}{note.PlainText}");
        }
        catch (COMException exception)
        {
            // Another app can hold the clipboard for a moment.
            TansyWindowsLogger.LogException("NoteClipboard.CopyAsync", exception);
            return;
        }

        button.Content = DoneIcon;
        await Task.Delay(1500);
        button.Content = CopyIcon;
    }
}
