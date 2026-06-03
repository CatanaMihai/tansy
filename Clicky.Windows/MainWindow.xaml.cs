using Clicky.Windows.Core;
using Clicky.Windows.ViewModels;
using System.ComponentModel;
using System.Windows;

namespace Clicky.Windows;

public partial class MainWindow : Window
{
    private MainWindowViewModel? mainWindowViewModel;
    private ConversationOrchestrator? conversationOrchestrator;
    private bool allowCloseToExit;

    public MainWindow()
    {
        InitializeComponent();
        Closing += HandleWindowClosing;
    }

    public void Initialize(MainWindowViewModel initializedMainWindowViewModel, ConversationOrchestrator initializedConversationOrchestrator)
    {
        mainWindowViewModel = initializedMainWindowViewModel;
        conversationOrchestrator = initializedConversationOrchestrator;
        DataContext = initializedMainWindowViewModel;
    }

    public void HideToTray() => Hide();

    public void AllowCloseToExit()
    {
        allowCloseToExit = true;
        Close();
    }

    private async void StartListeningButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is null) return;
        await conversationOrchestrator.RefreshPermissionsAsync();
        await conversationOrchestrator.StartAsync();
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is null) return;
        await conversationOrchestrator.StopAsync();
    }

    private async void RefreshChecksButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is null) return;
        await conversationOrchestrator.RefreshPermissionsAsync();
    }

    private async void OpenMicrophoneSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is null) return;
        await conversationOrchestrator.OpenMicrophonePrivacySettingsAsync();
    }

    private async void OpenDisplaySettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is null) return;
        await conversationOrchestrator.OpenScreenCaptureGuidanceAsync();
    }

    private void HideToTrayButton_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void SaveRuntimeSettingsButton_Click(object sender, RoutedEventArgs e) =>
        mainWindowViewModel?.SaveSettings();

    private void ClearTaskButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.ClearCurrentTaskMemory();

    private void ClearSessionButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.ClearSessionMemory();

    private void ClearLongTermButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.ClearLongTermMemory();

    private void ConfirmActionButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.ConfirmPendingAction();

    private void DenyActionButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.DenyPendingAction();


    private void HandleWindowClosing(object? sender, CancelEventArgs e)
    {
        if (allowCloseToExit) return;
        e.Cancel = true;
        HideToTray();
    }
}
