using Clicky.Windows.Configuration;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Services.Overlay;

public sealed class NoteOverlayService(UiPreferences preferences)
{
    private NoteOverlayWindow? noteWindow;
    private Action<SavedNote>? onNoteAdded;
    private Action<SavedNote>? onShowInNotes;

    public void Initialize(Action<SavedNote> initializedOnNoteAdded, Action<SavedNote> initializedOnShowInNotes)
    {
        onNoteAdded = initializedOnNoteAdded;
        onShowInNotes = initializedOnShowInNotes;
    }

    // Saves a new note and shows it on screen.
    public void ShowNote(string title, string content)
    {
        SavedNote note = new() { Title = string.IsNullOrWhiteSpace(title) ? "Note" : title.Trim(), Content = content };
        RunOnUiThread(() =>
        {
            onNoteAdded?.Invoke(note);
            Present(note);
        });
    }

    public void OpenNote(SavedNote note) => RunOnUiThread(() => Present(note));

    private void Present(SavedNote note)
    {
        noteWindow ??= new NoteOverlayWindow(preferences, shownNote => onShowInNotes?.Invoke(shownNote));
        noteWindow.ShowNote(note);
    }

    private static void RunOnUiThread(Action action)
    {
        try
        {
            System.Windows.Application.Current.Dispatcher.Invoke(action);
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("NoteOverlayService", exception);
        }
    }
}
