using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Desktop;
using NAudio.CoreAudioApi;

namespace Tansy.Windows.Services.Desktop;

public sealed class SystemControlService : ISystemControlService
{
    public SystemVolumeInfo GetCurrentVolume()
    {
        try
        {
            using MMDeviceEnumerator enumerator = new();
            using MMDevice device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            float scalar = device.AudioEndpointVolume.MasterVolumeLevelScalar;
            bool muted = device.AudioEndpointVolume.Mute;
            return new SystemVolumeInfo
            {
                VolumePercent = (int)Math.Round(scalar * 100),
                IsMuted = muted
            };
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("SystemControlService.GetCurrentVolume", ex);
            return new SystemVolumeInfo { VolumePercent = 0, IsMuted = false };
        }
    }

    public void SetVolume(int volumePercent)
    {
        try
        {
            int clamped = Math.Clamp(volumePercent, 0, 100);
            using MMDeviceEnumerator enumerator = new();
            using MMDevice device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            device.AudioEndpointVolume.MasterVolumeLevelScalar = clamped / 100f;
            if (device.AudioEndpointVolume.Mute)
            {
                device.AudioEndpointVolume.Mute = false;
            }
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("SystemControlService.SetVolume", ex);
        }
    }

    public void AdjustVolume(int delta)
    {
        try
        {
            using MMDeviceEnumerator enumerator = new();
            using MMDevice device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            float current = device.AudioEndpointVolume.MasterVolumeLevelScalar;
            float newValue = Math.Clamp(current + delta / 100f, 0f, 1f);
            device.AudioEndpointVolume.MasterVolumeLevelScalar = newValue;
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("SystemControlService.AdjustVolume", ex);
        }
    }

    public void SetMute(bool muted)
    {
        try
        {
            using MMDeviceEnumerator enumerator = new();
            using MMDevice device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            device.AudioEndpointVolume.Mute = muted;
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("SystemControlService.SetMute", ex);
        }
    }
}
