using Clicky.Windows.Core;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Services.Overlay;
using Clicky.Windows.ViewModels;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;

namespace Clicky.Windows;

public partial class MainWindow : Window
{
    private const string MaximizeIcon = "\uE922";
    private const string RestoreIcon = "\uE923";
    private ConversationOrchestrator? conversationOrchestrator;
    private bool allowCloseToExit;

    public MainWindow()
    {
        InitializeComponent();
        Closing += HandleWindowClosing;
        StateChanged += (_, _) => FitToWindowState();
        SourceInitialized += (_, _) => ThemeService.MatchWindowFrame(this);
    }

    public void Initialize(
        MainWindowViewModel viewModel,
        ConversationOrchestrator initializedConversationOrchestrator,
        NoteOverlayService noteOverlayService)
    {
        conversationOrchestrator = initializedConversationOrchestrator;
        DataContext = viewModel;
        Home.Initialize(viewModel, initializedConversationOrchestrator);
        Notes.Initialize(viewModel.Notes, noteOverlayService);
        Settings.Initialize(viewModel, initializedConversationOrchestrator, RestartClickyOnly);
    }

    public void HideToTray() => Hide();

    public void BringForward()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
    }

    public void ShowNotes()
    {
        NotesTab.IsChecked = true;
        BringForward();
    }

    public void AllowCloseToExit()
    {
        allowCloseToExit = true;
        // The overlay windows would otherwise keep the app alive.
        System.Windows.Application.Current.Shutdown();
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        // Home is checked while the window is still being built.
        if (Settings is null)
        {
            return;
        }
        Home.Visibility = HomeTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Notes.Visibility = NotesTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Settings.Visibility = SettingsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ListeningSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is null)
        {
            return;
        }

        if (conversationOrchestrator.IsRunning)
        {
            await conversationOrchestrator.StopAsync();
        }
        else
        {
            await conversationOrchestrator.StartAsync();
        }
    }

    // ── Window frame ────────────────────────────────────────────────

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void FitToWindowState()
    {
        bool isMaximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = isMaximized ? RestoreIcon : MaximizeIcon;
        // Windows pushes the edges of a maximized window past the screen by the width of its border.
        Root.Margin = isMaximized
            ? new Thickness(
                SystemParameters.WindowResizeBorderThickness.Left + 4,
                SystemParameters.WindowResizeBorderThickness.Top + 4,
                SystemParameters.WindowResizeBorderThickness.Right + 4,
                SystemParameters.WindowResizeBorderThickness.Bottom + 4)
            : new Thickness(0);
    }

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
                    Arguments = $"\"{assemblyPath}\" {SingleInstance.RestartArgument}",
                    UseShellExecute = true,
                    WorkingDirectory = AppContext.BaseDirectory
                };
            }
            else
            {
                restartStartInfo = new ProcessStartInfo
                {
                    FileName = currentExecutablePath,
                    Arguments = SingleInstance.RestartArgument,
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
