using Clicky.Windows.Core;
using Clicky.Windows.ViewModels;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfBrushes = System.Windows.Media.Brushes;

namespace Clicky.Windows;

public partial class MainWindow : Window
{
    private MainWindowViewModel? mainWindowViewModel;
    private ConversationOrchestrator? conversationOrchestrator;
    private bool allowCloseToExit;

    private static readonly WpfBrush ActiveNavBorder = new(WpfColor.FromRgb(59, 130, 246));
    private static readonly WpfBrush InactiveNavBorder = new(WpfColor.FromArgb(0, 0, 0, 0));
    private static readonly WpfBrush ActiveNavText = new(WpfColor.FromRgb(249, 250, 251));
    private static readonly WpfBrush InactiveNavText = new(WpfColor.FromRgb(156, 163, 175));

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

    // ── Tab navigation ──────────────────────────────────────────────

    private void NavHomeButton_Click(object sender, RoutedEventArgs e) => SwitchTab("Home");
    private void NavNotesButton_Click(object sender, RoutedEventArgs e) => SwitchTab("Notes");
    private void NavSettingsButton_Click(object sender, RoutedEventArgs e) => SwitchTab("Settings");

    private void SwitchTab(string tab)
    {
        HomeTabPanel.Visibility = tab == "Home" ? Visibility.Visible : Visibility.Collapsed;
        NotesTabPanel.Visibility = tab == "Notes" ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabPanel.Visibility = tab == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        SetNavItemActive(HomeNavBorder, HomeNavText, HomeNavIcon, tab == "Home");
        SetNavItemActive(NotesNavBorder, NotesNavText, NotesNavIcon, tab == "Notes");
        SetNavItemActive(SettingsNavBorder, SettingsNavText, SettingsNavIcon, tab == "Settings");

        if (mainWindowViewModel is not null)
        {
            mainWindowViewModel.ActiveTab = tab;
        }
    }

    private static void SetNavItemActive(
        System.Windows.Controls.Border border,
        System.Windows.Controls.TextBlock text,
        System.Windows.Shapes.Path icon,
        bool active)
    {
        border.BorderBrush = active ? ActiveNavBorder : InactiveNavBorder;
        text.Foreground = active ? ActiveNavText : InactiveNavText;
        icon.Fill = active ? ActiveNavText : InactiveNavText;
    }

    // ── Voice controls ──────────────────────────────────────────────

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

    // ── Tray / window ───────────────────────────────────────────────

    private void HideToTrayButton_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void SaveRuntimeSettingsButton_Click(object sender, RoutedEventArgs e) =>
        mainWindowViewModel?.SaveSettings();

    private void RestartClickyButton_Click(object sender, RoutedEventArgs e) =>
        RestartClickyOnly();

    // ── Memory ──────────────────────────────────────────────────────

    private void ClearTaskButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.ClearCurrentTaskMemory();

    private void ClearSessionButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.ClearSessionMemory();

    private void ClearLongTermButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.ClearLongTermMemory();

    // ── Confirmation ────────────────────────────────────────────────

    private void ConfirmActionButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.ConfirmPendingAction();

    private void DenyActionButton_Click(object sender, RoutedEventArgs e) =>
        conversationOrchestrator?.DenyPendingAction();

    // ── Typed input ─────────────────────────────────────────────────

    private async void SendTypedInputButton_Click(object sender, RoutedEventArgs e)
    {
        if (mainWindowViewModel is null) return;
        await mainWindowViewModel.SubmitTypedInputAsync();
        TypedInputBox.Focus();
    }

    private async void TypedInputBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && mainWindowViewModel is not null)
        {
            e.Handled = true;
            await mainWindowViewModel.SubmitTypedInputAsync();
        }
    }

    // ── Notes tab ───────────────────────────────────────────────────

    private void DeleteNoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string id)
        {
            mainWindowViewModel?.DeleteNote(id);
        }
    }

    // ── Window close ────────────────────────────────────────────────

    private void HandleWindowClosing(object? sender, CancelEventArgs e)
    {
        if (allowCloseToExit) return;
        e.Cancel = true;
        HideToTray();
    }

    private void RestartClickyOnly()
    {
        try
        {
            Process currentProcess = Process.GetCurrentProcess();
            string currentExecutablePath = currentProcess.MainModule?.FileName ?? "";

            if (string.IsNullOrWhiteSpace(currentExecutablePath))
            {
                return;
            }

            ProcessStartInfo restartStartInfo;
            string currentAssemblyPath = Environment.ProcessPath ?? "";

            if (currentExecutablePath.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                || currentExecutablePath.EndsWith("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                string assemblyPath = currentProcess.MainModule?.FileName ?? currentAssemblyPath;
                if (string.IsNullOrWhiteSpace(assemblyPath) || assemblyPath.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    assemblyPath = System.Reflection.Assembly.GetEntryAssembly()?.Location ?? "";
                }

                restartStartInfo = new ProcessStartInfo
                {
                    FileName = currentExecutablePath,
                    Arguments = $"\"{assemblyPath}\"",
                    UseShellExecute = true,
                    WorkingDirectory = AppContext.BaseDirectory
                };
            }
            else
            {
                restartStartInfo = new ProcessStartInfo
                {
                    FileName = currentExecutablePath,
                    UseShellExecute = true,
                    WorkingDirectory = AppContext.BaseDirectory
                };
            }

            Process.Start(restartStartInfo);
            allowCloseToExit = true;
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception exception)
        {
            System.Windows.MessageBox.Show(
                $"Clicky could not restart itself.\n\n{exception.Message}",
                "Restart failed",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
