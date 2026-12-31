using System.Windows;
using System.Windows.Interop;
using Clicky.Windows.Configuration;
using Microsoft.Win32;

namespace Clicky.Windows.Infrastructure;

// Switches between the light and dark colours, following Windows unless the user picked one.
public sealed class ThemeService : IDisposable
{
    private const int UseDarkTitleBar = 20;
    private readonly UiPreferences preferences;

    public static bool IsDark { get; private set; }
    public static event Action? ThemeChanged;

    public ThemeService(UiPreferences initializedPreferences)
    {
        preferences = initializedPreferences;
        preferences.Changed += Apply;
        SystemEvents.UserPreferenceChanged += HandleWindowsPreferenceChanged;
        Apply();
    }

    public void Dispose()
    {
        preferences.Changed -= Apply;
        SystemEvents.UserPreferenceChanged -= HandleWindowsPreferenceChanged;
    }

    public static void Use(bool isDark)
    {
        IsDark = isDark;
        System.Windows.Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Clicky.Windows;component/Themes/{(isDark ? "Dark" : "Light")}.xaml")
        };
        foreach (Window window in System.Windows.Application.Current.Windows)
        {
            MatchWindowFrame(window);
        }
        ThemeChanged?.Invoke();
    }

    // Tells Windows which shade to use for the window's border and shadow.
    public static void MatchWindowFrame(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            int useDark = IsDark ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, UseDarkTitleBar, ref useDark, sizeof(int));
        }
    }

    private void Apply()
    {
        bool isDark = preferences.Appearance switch
        {
            "light" => false,
            "dark" => true,
            _ => WindowsUsesDarkApps()
        };
        if (isDark != IsDark)
        {
            Use(isDark);
        }
    }

    private static bool WindowsUsesDarkApps() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    private void HandleWindowsPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
        {
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(Apply);
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
