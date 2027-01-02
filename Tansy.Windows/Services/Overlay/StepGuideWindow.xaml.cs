using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Overlay;

// The steps of a guide, beside the app it is about. Clicking it leaves the keyboard with that app,
// so that the user can go on typing where they were.
public partial class StepGuideWindow : Window
{
    private const double ScreenEdgeGap = 20;
    private const int CornerPreferenceAttribute = 33;
    private const int ExtendedStyleIndex = -20;
    private const int NeverActivateStyle = 0x08000000;
    private const int ToolWindowStyle = 0x00000080;

    private readonly Action<string> ask;
    private readonly Action close;
    private bool hasBeenPlaced;

    public StepGuideWindow(Action<string> initializedAsk, Action initializedClose)
    {
        InitializeComponent();
        ask = initializedAsk;
        close = initializedClose;
        SourceInitialized += HandleSourceInitialized;
        SizeChanged += (_, _) => KeepOnScreen();
    }

    // Off while Tansy works out the next step, so that a second click does not skip one.
    public bool CanAsk
    {
        set => NextButton.IsEnabled = StuckButton.IsEnabled = value;
    }

    public void ShowGuide(StepGuide guide)
    {
        TitleLabel.Text = guide.Title;
        ProgressLabel.Text = $"Step {guide.CurrentStep} of {guide.Steps.Count}";
        NextButton.Content = guide.IsOnLastStep ? "Finished" : "Next step";
        CodeLabel.Text = guide.Code;
        CodeBox.Visibility = guide.Code.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        StepsPanel.Children.Clear();
        for (int index = 0; index < guide.Steps.Count; index += 1)
        {
            StepsPanel.Children.Add(CreateRow(guide.Steps[index], index + 1, guide.CurrentStep));
        }

        Show();
        UpdateLayout();
        ((FrameworkElement)StepsPanel.Children[guide.CurrentStep - 1]).BringIntoView();
    }

    private static DockPanel CreateRow(string step, int number, int currentStep)
    {
        bool isDone = number < currentStep;
        bool isCurrent = number == currentStep;
        TextBlock mark = new() { Width = 24, Text = isDone ? "\uE73E" : $"{number}" };
        mark.SetResourceReference(StyleProperty, isDone ? "Icon" : "Body");
        mark.SetResourceReference(TextBlock.ForegroundProperty, isDone || isCurrent ? "AccentLabel" : "LabelTertiary");
        TextBlock words = new(new Run(step)) { TextWrapping = TextWrapping.Wrap };
        words.SetResourceReference(StyleProperty, "Body");
        words.SetResourceReference(TextBlock.ForegroundProperty, isCurrent ? "LabelPrimary" : "LabelTertiary");
        mark.FontWeight = words.FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal;
        mark.VerticalAlignment = VerticalAlignment.Top;
        return new DockPanel { Margin = new Thickness(0, 4, 0, 4), Children = { mark, words } };
    }

    private void KeepOnScreen()
    {
        Rect workArea = SystemParameters.WorkArea;
        if (!hasBeenPlaced)
        {
            hasBeenPlaced = true;
            Left = workArea.Right - ActualWidth - ScreenEdgeGap;
            Top = workArea.Bottom - ActualHeight - ScreenEdgeGap;
            return;
        }
        // It grows with longer steps. The user may have moved it to another screen.
        Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(Top, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - ActualHeight));
    }

    private void HandleSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        int roundCorners = 2;
        _ = DwmSetWindowAttribute(handle, CornerPreferenceAttribute, ref roundCorners, sizeof(int));
        ThemeService.MatchWindowFrame(this);
        _ = SetWindowLong(handle, ExtendedStyleIndex, GetWindowLong(handle, ExtendedStyleIndex) | NeverActivateStyle | ToolWindowStyle);
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        CanAsk = false;
        ask(NextButton.Content is "Finished" ? "I've done the last step." : "I've done this step. What's next?");
    }

    private void StuckButton_Click(object sender, RoutedEventArgs e)
    {
        CanAsk = false;
        ask("I'm stuck on this step. Show me again in a simpler way.");
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => close();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr window, int index, int newLong);
}
