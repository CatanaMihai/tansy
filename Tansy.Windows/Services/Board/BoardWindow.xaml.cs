using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tansy.Windows.Configuration;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Board;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Tansy.Windows.Services.Board;

// The window around the board. It never takes the keyboard when Tansy opens it.
public partial class BoardWindow : Window
{
    private const double ScreenEdgeGap = 20;
    private const int PictureEdge = 2400;
    private static readonly TimeSpan UndoDeleteTime = TimeSpan.FromSeconds(8);

    private readonly BoardDocument document;
    private readonly UiPreferences preferences;
    private readonly DispatcherTimer deletedTimer = new() { Interval = UndoDeleteTime };

    public BoardWindow(BoardDocument initializedDocument, UiPreferences initializedPreferences)
    {
        document = initializedDocument;
        preferences = initializedPreferences;
        InitializeComponent();

        Rect workArea = SystemParameters.WorkArea;
        Width = Math.Clamp(preferences.BoardWindowWidth, MinWidth, Math.Max(MinWidth, workArea.Width - (2 * ScreenEdgeGap)));
        Height = Math.Clamp(preferences.BoardWindowHeight, MinHeight, Math.Max(MinHeight, workArea.Height - (2 * ScreenEdgeGap)));
        Left = workArea.Right - Width - ScreenEdgeGap;
        Top = workArea.Top + ScreenEdgeGap;

        SourceInitialized += (_, _) => ThemeService.MatchWindowFrame(this);
        StateChanged += (_, _) => FitToWindowState();
        Board.StateChanged += ShowState;
        document.Changed += _ => ShowState();
        deletedTimer.Tick += (_, _) => HideDeletedBar();
        Board.Initialize(document);
        ShowState();
    }

    // Comes up above other windows, but the user can go on typing where they were.
    public void ShowWithoutFocus()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        if (!IsVisible)
        {
            // Windows cannot open a maximized window without giving it the keyboard.
            ShowActivated = WindowState == WindowState.Maximized;
            Show();
        }
        IntPtr handle = new WindowInteropHelper(this).Handle;
        const uint keepPlaceAndFocus = 0x0001 | 0x0002 | 0x0010;
        SetWindowPos(handle, TopmostWindows, 0, 0, 0, 0, keepPlaceAndFocus);
        if (!Topmost)
        {
            SetWindowPos(handle, NormalWindows, 0, 0, 0, 0, keepPlaceAndFocus);
        }
    }

    public void ShowDrawing(IReadOnlyList<BoardItem> newItems, Rect area, bool followsDrawing)
    {
        Board.Reveal(newItems);
        if (followsDrawing)
        {
            Board.KeepInView(area);
        }
    }

    public void RememberSize()
    {
        Rect bounds = WindowState == WindowState.Normal ? new Rect(0, 0, ActualWidth, ActualHeight) : RestoreBounds;
        if (!bounds.IsEmpty && bounds.Width > 0 && (bounds.Width != preferences.BoardWindowWidth || bounds.Height != preferences.BoardWindowHeight))
        {
            preferences.BoardWindowWidth = bounds.Width;
            preferences.BoardWindowHeight = bounds.Height;
            preferences.Save();
        }
    }

    private void ShowState()
    {
        BoardPage page = document.CurrentPage;
        if (!TitleBox.IsKeyboardFocused)
        {
            TitleBox.Text = page.Title;
        }
        PageLabel.Text = $"{document.CurrentIndex + 1} / {document.PageCount}";
        PreviousButton.IsEnabled = document.CurrentIndex > 0;
        NextButton.IsEnabled = document.CurrentIndex < document.PageCount - 1;
        UndoButton.IsEnabled = page.CanUndo;
        RedoButton.IsEnabled = page.CanRedo;
        EmptyHint.Visibility = page.Items.Count == 0 && Board.Tool == BoardTool.Select && !Board.IsEditingText ? Visibility.Visible : Visibility.Collapsed;
        StyleBar.Visibility = Board.Tool != BoardTool.Select || Board.HasSelection ? Visibility.Visible : Visibility.Collapsed;

        Check(ToolList, Board.Tool.ToString());
        Check(ColorList, Board.DrawingColor);
        Check(ThicknessList, Board.DrawingThickness.ToString(CultureInfo.InvariantCulture));
        FillSwitch.IsChecked = Board.DrawingIsFilled;
    }

    private static void Check(StackPanel choices, string value)
    {
        foreach (RadioButton choice in choices.Children)
        {
            choice.IsChecked = (string)choice.CommandParameter == value;
        }
    }

    // ── Tools ─────────────────────────────────────────────────────────

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        // The first tool is checked while the window is still being built.
        BoardTool tool = Enum.Parse<BoardTool>((string)((RadioButton)sender).CommandParameter);
        if (IsInitialized && Board.Tool != tool)
        {
            Board.Tool = tool;
            Board.Focus();
        }
    }

    private void Color_Click(object sender, RoutedEventArgs e) => Board.UseColor((string)((RadioButton)sender).CommandParameter);

    private void Thickness_Click(object sender, RoutedEventArgs e) =>
        Board.UseThickness(double.Parse((string)((RadioButton)sender).CommandParameter, CultureInfo.InvariantCulture));

    private void FillSwitch_Click(object sender, RoutedEventArgs e) => Board.UseFill(FillSwitch.IsChecked == true);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        bool isTyping = TitleBox.IsKeyboardFocused || Board.IsEditingText;
        if (!e.Handled && !isTyping && Board.HandleKey(e))
        {
            e.Handled = true;
        }
    }

    // ── Pages ─────────────────────────────────────────────────────────

    private void PreviousButton_Click(object sender, RoutedEventArgs e) => document.ShowPage(document.CurrentIndex - 1);

    private void NextButton_Click(object sender, RoutedEventArgs e) => document.ShowPage(document.CurrentIndex + 1);

    private void NewPageButton_Click(object sender, RoutedEventArgs e) => document.StartPage("");

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        Board.FinishEditing();
        if (document.CurrentPage.IsBlank && document.PageCount == 1)
        {
            return;
        }
        document.DeleteCurrentPage();
        DeletedBar.Visibility = Visibility.Visible;
        deletedTimer.Stop();
        deletedTimer.Start();
    }

    private void UndoDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        HideDeletedBar();
        document.RestoreDeletedPage();
    }

    private void HideDeletedBar()
    {
        deletedTimer.Stop();
        DeletedBar.Visibility = Visibility.Collapsed;
    }

    private void TitleBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => document.Rename(document.CurrentPage, TitleBox.Text.Trim());

    private void TitleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            Board.Focus();
        }
    }

    // ── Toolbar ───────────────────────────────────────────────────────

    private void UndoButton_Click(object sender, RoutedEventArgs e) => document.Undo();

    private void RedoButton_Click(object sender, RoutedEventArgs e) => document.Redo();

    private void FitButton_Click(object sender, RoutedEventArgs e) => Board.FitToPage();

    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        Board.FinishEditing();
        if (BoardService.RenderPage(document.CurrentPage, PictureEdge, out _) is not { } picture)
        {
            return;
        }
        try
        {
            System.Windows.Clipboard.SetImage(picture);
            CopyButton.Content = "\uE73E";
            await Task.Delay(1500);
            CopyButton.Content = "\uE8C8";
        }
        catch (ExternalException exception)
        {
            // Another app is holding the clipboard.
            TansyWindowsLogger.LogException("BoardWindow.Copy", exception);
        }
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        PinButton.SetResourceReference(ForegroundProperty, Topmost ? "AccentLabel" : "LabelSecondary");
        PinButton.Content = Topmost ? "\uE841" : "\uE718";
        PinButton.ToolTip = Topmost ? "Stays on top. Click to let other windows cover it." : "Keep on top";
    }

    // ── Window frame ──────────────────────────────────────────────────

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    // Closing only hides it, so that it opens again as it was.
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = true;
        Board.FinishEditing();
        RememberSize();
        document.SaveNow();
        Hide();
    }

    private void FitToWindowState()
    {
        bool isMaximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = isMaximized ? "\uE923" : "\uE922";
        // Windows pushes the edges of a maximized window past the screen by the width of its border.
        Root.Margin = isMaximized
            ? new Thickness(
                SystemParameters.WindowResizeBorderThickness.Left + 4,
                SystemParameters.WindowResizeBorderThickness.Top + 4,
                SystemParameters.WindowResizeBorderThickness.Right + 4,
                SystemParameters.WindowResizeBorderThickness.Bottom + 4)
            : new Thickness(0);
    }

    private static readonly IntPtr TopmostWindows = new(-1);
    private static readonly IntPtr NormalWindows = new(-2);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
