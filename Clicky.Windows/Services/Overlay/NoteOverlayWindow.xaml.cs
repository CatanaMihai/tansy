using System.Windows;
using System.Windows.Input;

namespace Clicky.Windows.Services.Overlay;

public partial class NoteOverlayWindow : Window
{
    public bool IsPinned { get; private set; }

    public NoteOverlayWindow()
    {
        InitializeComponent();
        PositionAtTopRight();
    }

    public void SetTitle(string title)
    {
        TitleLabel.Text = string.IsNullOrWhiteSpace(title) ? "Clicky Note" : title;
    }

    public void SetContent(string content)
    {
        ContentText.Text = content;
    }

    private void PositionAtTopRight()
    {
        System.Windows.Forms.Screen primaryScreen = System.Windows.Forms.Screen.PrimaryScreen
            ?? System.Windows.Forms.Screen.AllScreens[0];

        Left = primaryScreen.WorkingArea.Right - Width - 20;
        Top = primaryScreen.WorkingArea.Top + 20;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        IsPinned = !IsPinned;
        PinButton.Foreground = IsPinned
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 139, 253))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(139, 148, 158));
    }
}
