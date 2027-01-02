using System.Windows;
using Tansy.Windows.Core;
using Tansy.Windows.ViewModels;

namespace Tansy.Windows.Views;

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

    private async void ConnectLightsButton_Click(object sender, RoutedEventArgs e) => await ConnectLightsAsync();

    private async void GoveeKeyBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            await ConnectLightsAsync();
        }
    }

    private async Task ConnectLightsAsync()
    {
        if (viewModel is not null && await viewModel.ConnectLightsAsync(GoveeKeyBox.Password))
        {
            GoveeKeyBox.Clear();
        }
    }

    private async void RefreshLightsButton_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel is not null)
        {
            await viewModel.RefreshLightsAsync();
        }
    }

    private void DisconnectLightsButton_Click(object sender, RoutedEventArgs e) => viewModel?.DisconnectLights();

    private async void ConnectTvButton_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel is not null)
        {
            await viewModel.ConnectTvAsync();
        }
    }

    private void TvHomeRenewedButton_Click(object sender, RoutedEventArgs e) => viewModel?.MarkTvHomeRenewed();

    private void DisconnectTvButton_Click(object sender, RoutedEventArgs e) => viewModel?.DisconnectTv();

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
