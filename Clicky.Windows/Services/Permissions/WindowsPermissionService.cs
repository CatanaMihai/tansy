using Clicky.Windows.Models;
using Microsoft.Win32;
using System.Diagnostics;
using Clicky.Windows.Contracts;
using System.Windows.Forms;

namespace Clicky.Windows.Services.Permissions;

public sealed class WindowsPermissionService : IPermissionService
{
    public Task<PermissionSnapshot> GetPermissionSnapshotAsync(CancellationToken cancellationToken)
    {
        bool hasMicrophoneAccess = GetMicrophoneAccess();
        bool hasScreenCaptureAccess = Screen.AllScreens.Length > 0;
        bool hasGlobalShortcutAccess = true;

        return Task.FromResult(new PermissionSnapshot
        {
            HasMicrophoneAccess = hasMicrophoneAccess,
            HasScreenCaptureAccess = hasScreenCaptureAccess,
            HasGlobalShortcutAccess = hasGlobalShortcutAccess,
            MicrophoneStatusText = hasMicrophoneAccess
                ? "Microphone is available."
                : "Microphone access looks blocked or no recording device is available.",
            ScreenCaptureStatusText = hasScreenCaptureAccess
                ? $"Screen capture can see {Screen.AllScreens.Length} display(s)."
                : "Windows is not currently exposing any displays to the app.",
            GlobalShortcutStatusText = hasGlobalShortcutAccess
                ? "Global Ctrl + Alt shortcut is available."
                : "Global shortcut hook is not available."
        });
    }

    public async Task<bool> CheckMicrophoneAccessAsync(CancellationToken cancellationToken)
    {
        PermissionSnapshot permissionSnapshot = await GetPermissionSnapshotAsync(cancellationToken);
        return permissionSnapshot.HasMicrophoneAccess;
    }

    public async Task<bool> CheckScreenCaptureAccessAsync(CancellationToken cancellationToken)
    {
        PermissionSnapshot permissionSnapshot = await GetPermissionSnapshotAsync(cancellationToken);
        return permissionSnapshot.HasScreenCaptureAccess;
    }

    public async Task<bool> CheckGlobalShortcutAccessAsync(CancellationToken cancellationToken)
    {
        PermissionSnapshot permissionSnapshot = await GetPermissionSnapshotAsync(cancellationToken);
        return permissionSnapshot.HasGlobalShortcutAccess;
    }

    public Task OpenMicrophonePrivacySettingsAsync(CancellationToken cancellationToken)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "ms-settings:privacy-microphone",
            UseShellExecute = true
        });

        return Task.CompletedTask;
    }

    public Task OpenScreenCaptureGuidanceAsync(CancellationToken cancellationToken)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "ms-settings:display",
            UseShellExecute = true
        });

        return Task.CompletedTask;
    }

    private static bool GetMicrophoneAccess()
    {
        if (NAudio.Wave.WaveIn.DeviceCount <= 0)
        {
            return false;
        }

        string? consentValue = ReadCapabilityConsentValue(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone");
        if (string.Equals(consentValue, "Deny", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static string? ReadCapabilityConsentValue(string registryPath)
    {
        using RegistryKey? registryKey = Registry.CurrentUser.OpenSubKey(registryPath);
        return registryKey?.GetValue("Value") as string;
    }
}
