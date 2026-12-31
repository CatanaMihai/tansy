using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Clicky.Windows.Configuration;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Views;

namespace Clicky.Windows.Services.Overlay;

// A note floating beside whatever the user is studying. It never takes the keyboard when it appears.
public partial class NoteOverlayWindow : Window
{
    private const double ScreenEdgeGap = 20;
    private const double TextSizeStep = 0.1;
    private const int EnterSizeMoveMessage = 0x0231;
    private const int ExitSizeMoveMessage = 0x0232;
    private const int CornerPreferenceAttribute = 33;

    private readonly UiPreferences preferences;
    private readonly Action<SavedNote> showInNotes;
    private SavedNote? note;
    private System.Windows.Size sizeBeforeDrag;

    public NoteOverlayWindow(UiPreferences initializedPreferences, Action<SavedNote> initializedShowInNotes)
    {
        InitializeComponent();
        preferences = initializedPreferences;
        showInNotes = initializedShowInNotes;
        Width = Math.Clamp(preferences.NoteWindowWidth, MinWidth, SystemParameters.WorkArea.Width - 2 * ScreenEdgeGap);
        Left = SystemParameters.WorkArea.Right - Width - ScreenEdgeGap;
        Top = SystemParameters.WorkArea.Top + ScreenEdgeGap;
        Reader.TextScale = preferences.NoteScale;
        preferences.Changed += () => Reader.TextScale = preferences.NoteScale;
        SourceInitialized += HandleSourceInitialized;
        ShowPinState();
    }

    public void ShowNote(SavedNote noteToShow)
    {
        note = noteToShow;
        TitleLabel.Text = noteToShow.Title;
        Reader.NoteContent = noteToShow.Content;
        Show();
        Dispatcher.InvokeAsync(FitHeight, DispatcherPriority.Loaded);
    }

    // A short note gets a short window. A long one stops at the height the user last chose.
    private void FitHeight()
    {
        if (FindScrollViewer(Reader) is not { } scroller)
        {
            return;
        }
        scroller.ScrollToTop();
        double tallest = Math.Min(preferences.NoteWindowHeight, SystemParameters.WorkArea.Height - 2 * ScreenEdgeGap);
        double wanted = ActualHeight - scroller.ViewportHeight + scroller.ExtentHeight;
        Height = Math.Clamp(wanted, MinHeight, Math.Max(MinHeight, tallest));
        Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(Top, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height));
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index += 1)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } scroller)
            {
                return scroller;
            }
        }
        return null;
    }

    private void HandleSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        int roundCorners = 2;
        _ = DwmSetWindowAttribute(handle, CornerPreferenceAttribute, ref roundCorners, sizeof(int));
        ThemeService.MatchWindowFrame(this);
        HwndSource.FromHwnd(handle)?.AddHook(RememberChosenSize);
    }

    // Remembers the size only when the user drags an edge, not when the window fits itself to a note.
    private IntPtr RememberChosenSize(IntPtr window, int message, IntPtr wordParameter, IntPtr longParameter, ref bool isHandled)
    {
        if (message == EnterSizeMoveMessage)
        {
            sizeBeforeDrag = new System.Windows.Size(ActualWidth, ActualHeight);
        }
        else if (message == ExitSizeMoveMessage && (Math.Abs(sizeBeforeDrag.Width - ActualWidth) > 1 || Math.Abs(sizeBeforeDrag.Height - ActualHeight) > 1))
        {
            preferences.NoteWindowWidth = ActualWidth;
            preferences.NoteWindowHeight = ActualHeight;
            preferences.Save();
        }
        return IntPtr.Zero;
    }

    private void ShowPinState()
    {
        PinButton.SetResourceReference(ForegroundProperty, Topmost ? "AccentLabel" : "LabelSecondary");
        PinButton.Content = Topmost ? "\uE841" : "\uE718";
        PinButton.ToolTip = Topmost ? "Stays on top. Click to let other windows cover it." : "Keep on top";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        ShowPinState();
    }

    private void ShowInNotesButton_Click(object sender, RoutedEventArgs e)
    {
        if (note is not null)
        {
            showInNotes(note);
            Hide();
        }
    }

    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (note is not null)
        {
            await NoteClipboard.CopyAsync(note, CopyButton);
        }
    }

    private void SmallerTextButton_Click(object sender, RoutedEventArgs e) => preferences.ChangeNoteScale(-TextSizeStep);

    private void LargerTextButton_Click(object sender, RoutedEventArgs e) => preferences.ChangeNoteScale(TextSizeStep);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
