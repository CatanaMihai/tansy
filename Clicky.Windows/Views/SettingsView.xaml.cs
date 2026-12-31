using System.Windows;
using Clicky.Windows.Core;
using Clicky.Windows.ViewModels;

namespace Clicky.Windows.Views;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    private const string ForgetEverythingLabel = "Forget everything";
    private MainWindowViewModel? viewModel;
    private ConversationOrchestrator? conversationOrchestrator;
    private Action? restart;

    public SettingsView() => InitializeComponent();

    public void Initialize(MainWindowViewModel initializedViewModel, ConversationOrchestrator initializedConversationOrchestrator, Action initializedRestart)
    {
        viewModel = initializedViewModel;
        conversationOrchestrator = initializedConversationOrchestrator;
        restart = initializedRestart;
        (viewModel.Appearance switch
        {
            "light" => AppearanceLight,
            "dark" => AppearanceDark,
            _ => AppearanceAuto
        }).IsChecked = true;
    }

    private void AppearanceButton_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel is not null && sender is FrameworkElement { Tag: string appearance })
        {
            viewModel.Appearance = appearance;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel?.SaveSettings() == true)
        {
            restart?.Invoke();
        }
    }

    private void ForgetConversationButton_Click(object sender, RoutedEventArgs e) => conversationOrchestrator?.ClearSessionMemory();

    // Cannot be undone, so it takes a second click.
    private async void ForgetEverythingButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForgetEverythingButton.Content is ForgetEverythingLabel)
        {
            ForgetEverythingButton.Content = "Click again to forget everything";
            await Task.Delay(4000);
        }
        else
        {
            conversationOrchestrator?.ClearSessionMemory();
            conversationOrchestrator?.ClearLongTermMemory();
        }
        ForgetEverythingButton.Content = ForgetEverythingLabel;
    }

    private async void MicrophoneSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is not null)
        {
            await conversationOrchestrator.OpenMicrophonePrivacySettingsAsync();
        }
    }

    private async void DisplaySettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is not null)
        {
            await conversationOrchestrator.OpenScreenCaptureGuidanceAsync();
        }
    }

    private async void RefreshPermissionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is not null)
        {
            await conversationOrchestrator.RefreshPermissionsAsync();
        }
    }
}
