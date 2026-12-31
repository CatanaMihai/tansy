using System.IO;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;
using NAudio.CoreAudioApi;

namespace Clicky.Windows.Services.Desktop;

public sealed class SystemControlService : ISystemControlService
{
    // Remembers what was muted, so a crash while listening cannot leave the computer silent.
    private static readonly string MutedDevicesFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clicky", "muted-while-listening.txt");
    private readonly object listeningMuteLock = new();

    public SystemControlService()
    {
        RestoreAfterListening();
    }

    public void MuteForListening()
    {
        lock (listeningMuteLock)
        {
            if (File.Exists(MutedDevicesFilePath))
            {
                return;
            }

            try
            {
                using MMDeviceEnumerator enumerator = new();
                List<MMDevice> audibleDevices = enumerator
                    .EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                    .Where(device => !device.AudioEndpointVolume.Mute)
                    .ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(MutedDevicesFilePath)!);
                File.WriteAllLines(MutedDevicesFilePath, audibleDevices.Select(device => device.ID));
                foreach (MMDevice device in audibleDevices)
                {
                    device.AudioEndpointVolume.Mute = true;
                    device.Dispose();
                }
            }
            catch (Exception exception)
            {
                ClickyWindowsLogger.LogException("SystemControlService.MuteForListening", exception);
            }
        }
    }

    public void RestoreAfterListening()
    {
        lock (listeningMuteLock)
        {
            if (!File.Exists(MutedDevicesFilePath))
            {
                return;
            }

            using MMDeviceEnumerator enumerator = new();
            foreach (string deviceId in File.ReadAllLines(MutedDevicesFilePath))
            {
                try
                {
                    using MMDevice device = enumerator.GetDevice(deviceId);
                    device.AudioEndpointVolume.Mute = false;
                }
                catch (Exception exception)
                {
                    // The device may have been unplugged.
                    ClickyWindowsLogger.LogException("SystemControlService.RestoreAfterListening", exception);
                }
            }

            File.Delete(MutedDevicesFilePath);
        }
    }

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
            ClickyWindowsLogger.LogException("SystemControlService.GetCurrentVolume", ex);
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
            ClickyWindowsLogger.LogException("SystemControlService.SetVolume", ex);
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
            ClickyWindowsLogger.LogException("SystemControlService.AdjustVolume", ex);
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
            ClickyWindowsLogger.LogException("SystemControlService.SetMute", ex);
        }
    }
}
