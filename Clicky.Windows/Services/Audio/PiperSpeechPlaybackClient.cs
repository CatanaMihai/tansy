using System.Diagnostics;
using System.IO;
using System.Text;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using NAudio.Wave;

namespace Clicky.Windows.Services.Audio;

public sealed class PiperSpeechPlaybackClient : ISpeechPlaybackClient
{
    private readonly LocalRuntimeOptions localRuntimeOptions;
    private readonly SemaphoreSlim playbackLock = new(1, 1);

    private WaveOutEvent? currentWaveOutEvent;
    private WaveFileReader? currentWaveFileReader;
    private FileStream? currentAudioFileStream;
    private string? currentAudioPath;

    public event EventHandler? PlaybackStarted;
    public event EventHandler? PlaybackCompleted;

    public PiperSpeechPlaybackClient(LocalRuntimeOptions initializedLocalRuntimeOptions)
    {
        localRuntimeOptions = initializedLocalRuntimeOptions;
    }

    public async Task SpeakTextAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(localRuntimeOptions.PiperExecutablePath) || !File.Exists(localRuntimeOptions.PiperExecutablePath))
        {
            throw new InvalidOperationException("Piper executable path is not configured or does not exist.");
        }

        if (string.IsNullOrWhiteSpace(localRuntimeOptions.PiperModelPath) || !File.Exists(localRuntimeOptions.PiperModelPath))
        {
            throw new InvalidOperationException("Piper model path is not configured or does not exist.");
        }

        await playbackLock.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);

            string tempAudioPath = Path.Combine(Path.GetTempPath(), $"clicky-piper-{Guid.NewGuid():N}.wav");
            try
            {
                await RenderSpeechAsync(text, tempAudioPath, cancellationToken).ConfigureAwait(false);
                await PlayWaveFileAsync(tempAudioPath, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await StopCoreAsync().ConfigureAwait(false);
                TryDeleteFile(tempAudioPath);
            }
        }
        finally
        {
            playbackLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await playbackLock.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            playbackLock.Release();
        }
    }

    private async Task RenderSpeechAsync(string text, string outputPath, CancellationToken cancellationToken)
    {
        string arguments = BuildArguments(outputPath);
        ProcessStartInfo startInfo = new()
        {
            FileName = localRuntimeOptions.PiperExecutablePath,
            Arguments = arguments,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using Process process = new()
        {
            StartInfo = startInfo
        };

        ClickyWindowsLogger.Log($"PiperSpeechPlaybackClient: starting '{startInfo.FileName}' {startInfo.Arguments}");

        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start Piper.");
        }

        await using (StreamWriter standardInput = process.StandardInput)
        {
            await standardInput.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        string standardError = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Piper failed with exit code {process.ExitCode}: {standardError}".Trim());
        }

        if (!File.Exists(outputPath))
        {
            throw new InvalidOperationException("Piper completed without producing audio output.");
        }
    }

    private string BuildArguments(string outputPath)
    {
        StringBuilder stringBuilder = new();
        stringBuilder.Append("--model ");
        stringBuilder.Append('"').Append(localRuntimeOptions.PiperModelPath).Append('"');
        stringBuilder.Append(" --output_file ");
        stringBuilder.Append('"').Append(outputPath).Append('"');

        if (localRuntimeOptions.PiperSpeakerId is int speakerId)
        {
            stringBuilder.Append(" --speaker ");
            stringBuilder.Append(speakerId);
        }

        return stringBuilder.ToString();
    }

    private async Task PlayWaveFileAsync(string audioPath, CancellationToken cancellationToken)
    {
        currentAudioPath = audioPath;
        currentAudioFileStream = File.Open(audioPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        currentWaveFileReader = new WaveFileReader(currentAudioFileStream);
        currentWaveOutEvent = new WaveOutEvent();

        TaskCompletionSource playbackCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

        currentWaveOutEvent.PlaybackStopped += (_, _) =>
        {
            PlaybackCompleted?.Invoke(this, EventArgs.Empty);
            playbackCompletionSource.TrySetResult();
        };

        currentWaveOutEvent.Init(currentWaveFileReader);
        PlaybackStarted?.Invoke(this, EventArgs.Empty);
        currentWaveOutEvent.Play();

        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            currentWaveOutEvent?.Stop();
            playbackCompletionSource.TrySetCanceled(cancellationToken);
        });

        await playbackCompletionSource.Task.ConfigureAwait(false);
    }

    private Task StopCoreAsync()
    {
        currentWaveOutEvent?.Stop();
        currentWaveOutEvent?.Dispose();
        currentWaveOutEvent = null;

        currentWaveFileReader?.Dispose();
        currentWaveFileReader = null;

        currentAudioFileStream?.Dispose();
        currentAudioFileStream = null;

        if (!string.IsNullOrWhiteSpace(currentAudioPath))
        {
            TryDeleteFile(currentAudioPath);
            currentAudioPath = null;
        }

        return Task.CompletedTask;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("PiperSpeechPlaybackClient.TryDeleteFile", exception);
        }
    }
}
