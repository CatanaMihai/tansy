using System.IO;
using System.Text.Json;
using NAudio.CoreAudioApi;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Desktop;

// Turns other apps down during a spoken request, the way smart speakers do. It changes each
// app's own volume, because muting or changing the whole sound device made an audible click.
public sealed class OtherAppsVolume : IOtherAppsVolume
{
    private const float DimmedShare = 0.2f;
    private const int FadeSteps = 8;
    private static readonly TimeSpan FadeDownTime = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan FadeUpTime = TimeSpan.FromMilliseconds(320);

    // Windows remembers app volumes, so a crash while they are down must not leave them there.
    private static readonly string OriginalVolumesFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tansy", "volumes-while-listening.json");

    private readonly object stateLock = new();
    private readonly Dictionary<string, float> originalVolumes = [];
    private Task lastChange;
    private bool shouldBeDimmed;

    public OtherAppsVolume()
    {
        lastChange = Task.Run(RestoreAfterCrash);
    }

    public void Dim() => Request(true);

    public void Restore() => Request(false);

    // Tansy is closing, so there is no later chance.
    public void RestoreNow()
    {
        Restore();
        lastChange.Wait(TimeSpan.FromSeconds(2));
    }

    private void Request(bool dimmed)
    {
        lock (stateLock)
        {
            if (shouldBeDimmed == dimmed)
            {
                return;
            }

            shouldBeDimmed = dimmed;
            lastChange = lastChange.ContinueWith(_ => Apply(dimmed), TaskScheduler.Default);
        }
    }

    private void Apply(bool dimmed)
    {
        try
        {
            lock (stateLock)
            {
                if (shouldBeDimmed != dimmed)
                {
                    // It changed again before this one had its turn.
                    return;
                }
            }

            using MMDeviceEnumerator enumerator = new();
            List<(SimpleAudioVolume Volume, float From, float To)> changes = [];
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                SessionCollection sessions = device.AudioSessionManager.Sessions;
                for (int index = 0; index < sessions.Count; index += 1)
                {
                    AudioSessionControl session = sessions[index];
                    if (session.GetProcessID == Environment.ProcessId)
                    {
                        continue;
                    }

                    if (PlanChange(session, dimmed) is { } target)
                    {
                        changes.Add((session.SimpleAudioVolume, session.SimpleAudioVolume.Volume, target));
                    }
                }
            }

            if (dimmed)
            {
                SaveOriginalVolumes();
            }

            Fade(changes, dimmed ? FadeDownTime : FadeUpTime);
            if (!dimmed)
            {
                originalVolumes.Clear();
                File.Delete(OriginalVolumesFilePath);
            }
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("OtherAppsVolume.Apply", exception);
        }
    }

    private float? PlanChange(AudioSessionControl session, bool dimmed)
    {
        string sessionId = session.GetSessionInstanceIdentifier;
        float volume = session.SimpleAudioVolume.Volume;
        if (dimmed)
        {
            if (session.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive || volume <= 0)
            {
                return null;
            }

            originalVolumes.TryAdd(sessionId, volume);
            return originalVolumes[sessionId] * DimmedShare;
        }

        // Someone who moved the slider in the meantime wants what they chose.
        return originalVolumes.TryGetValue(sessionId, out float original) && Math.Abs(volume - original * DimmedShare) < 0.02f
            ? original
            : null;
    }

    private static void Fade(List<(SimpleAudioVolume Volume, float From, float To)> changes, TimeSpan duration)
    {
        for (int step = 1; step <= FadeSteps && changes.Count > 0; step += 1)
        {
            foreach ((SimpleAudioVolume volume, float from, float to) in changes)
            {
                volume.Volume = step == FadeSteps ? to : from + (to - from) * step / FadeSteps;
            }

            Thread.Sleep(duration / FadeSteps);
        }
    }

    private void SaveOriginalVolumes()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OriginalVolumesFilePath)!);
        File.WriteAllText(OriginalVolumesFilePath, JsonSerializer.Serialize(originalVolumes));
    }

    private void RestoreAfterCrash()
    {
        try
        {
            if (!File.Exists(OriginalVolumesFilePath))
            {
                return;
            }

            foreach ((string sessionId, float volume) in JsonSerializer.Deserialize<Dictionary<string, float>>(File.ReadAllText(OriginalVolumesFilePath)) ?? [])
            {
                originalVolumes[sessionId] = volume;
            }

            TansyWindowsLogger.Log($"OtherAppsVolume: putting {originalVolumes.Count} app volume(s) back after an unexpected stop.");
            Apply(false);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("OtherAppsVolume.RestoreAfterCrash", exception);
        }
    }
}
