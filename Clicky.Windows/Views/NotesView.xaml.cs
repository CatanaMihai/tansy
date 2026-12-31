using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Services.Overlay;
using Clicky.Windows.ViewModels;

namespace Clicky.Windows.Views;

public partial class NotesView : System.Windows.Controls.UserControl
{
    private const double TextSizeStep = 0.1;
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(8);
    private readonly DispatcherTimer undoTimer = new() { Interval = UndoTime };
    private NotesViewModel? viewModel;
    private NoteOverlayService? noteOverlayService;

    public NotesView()
    {
        InitializeComponent();
        undoTimer.Tick += (_, _) =>
        {
            undoTimer.Stop();
            viewModel?.DismissUndo();
        };
        // The title lines up with the text, which gets wider margins in a wide window.
        Reader.SizeChanged += (_, _) => AlignHeader();
    }

    public void Initialize(NotesViewModel initializedViewModel, NoteOverlayService initializedNoteOverlayService)
    {
        viewModel = initializedViewModel;
        noteOverlayService = initializedNoteOverlayService;
        DataContext = initializedViewModel;
        viewModel.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(NotesViewModel.TextScale) or nameof(NotesViewModel.SelectedNote))
            {
                AlignHeader();
            }
        };
    }

    private void AlignHeader()
    {
        if (Reader.Document is { } page)
        {
            NoteHeader.Margin = NoteHeader.Margin with { Left = page.PagePadding.Left, Right = page.PagePadding.Right };
        }
    }

    private void SmallerTextButton_Click(object sender, RoutedEventArgs e) => viewModel?.ChangeTextSize(-TextSizeStep);

    private void LargerTextButton_Click(object sender, RoutedEventArgs e) => viewModel?.ChangeTextSize(TextSizeStep);

    private void PopOutButton_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel?.SelectedNote is { } note)
        {
            noteOverlayService?.OpenNote(note);
        }
    }

    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel?.SelectedNote is { } note)
        {
            await NoteClipboard.CopyAsync(note, CopyButton);
        }
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e) => Delete();

    private void NoteList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            Delete();
        }
    }

    private void Delete()
    {
        viewModel?.DeleteSelected();
        undoTimer.Stop();
        undoTimer.Start();
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        undoTimer.Stop();
        viewModel?.UndoDelete();
    }
}
