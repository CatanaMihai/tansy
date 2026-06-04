using Clicky.Windows.Infrastructure;

namespace Clicky.Windows.Services.Overlay;

public sealed class NoteOverlayService
{
    private NoteOverlayWindow? noteWindow;
    private Action<string, string>? onNoteAdded;

    public void SetNoteAddedCallback(Action<string, string> callback)
    {
        onNoteAdded = callback;
    }

    public void ShowNote(string title, string content)
    {
        try
        {
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (noteWindow is null)
                {
                    noteWindow = new NoteOverlayWindow();
                }

                noteWindow.SetTitle(title);
                noteWindow.SetContent(content);

                if (!noteWindow.IsVisible)
                {
                    noteWindow.Show();
                }
                else
                {
                    noteWindow.Activate();
                }
            });

            onNoteAdded?.Invoke(title, content);
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("NoteOverlayService.ShowNote", exception);
        }
    }

    public void UpdateContent(string newContent)
    {
        try
        {
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (noteWindow is null)
                {
                    return;
                }

                noteWindow.SetContent(newContent);
            });
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("NoteOverlayService.UpdateContent", exception);
        }
    }

    public void CloseNote(bool respectPin = true)
    {
        try
        {
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (noteWindow is null)
                {
                    return;
                }

                if (respectPin && noteWindow.IsPinned)
                {
                    return;
                }

                noteWindow.Hide();
            });
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("NoteOverlayService.CloseNote", exception);
        }
    }
}
