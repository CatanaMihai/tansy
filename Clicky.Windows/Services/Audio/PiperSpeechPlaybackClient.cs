using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using NAudio.Wave;

namespace Clicky.Windows.Services.Audio;

// Piper speaks each line it receives as soon as it arrives. Loading its voice takes about a
// second, so one process is started ahead of time and left waiting for the next thing to say.
public sealed class PiperSpeechPlaybackClient : ISpeechPlaybackClient, IDisposable
{
    private readonly LocalRuntimeOptions localRuntimeOptions;
    private readonly SemaphoreSlim playbackLock = new(1, 1);
    private readonly object preparedProcessLock = new();
    private Process? preparedProcess;
    private CancellationTokenSource? currentPlaybackCancellation;
    private bool isDisposed;

    public event EventHandler? PlaybackStarted;
    public event EventHandler? PlaybackCompleted;

    public PiperSpeechPlaybackClient(LocalRuntimeOptions initializedLocalRuntimeOptions)
    {
        localRuntimeOptions = initializedLocalRuntimeOptions;
        PrepareNextProcess();
    }

    public Task SpeakTextAsync(string text, CancellationToken cancellationToken) =>
        SpeakSentencesAsync(ToSentenceStream(text), cancellationToken);

    public async Task SpeakSentencesAsync(IAsyncEnumerable<string> sentences, CancellationToken cancellationToken)
    {
        RequireConfiguredFiles();
        await playbackLock.WaitAsync(cancellationToken);
        using CancellationTokenSource playbackCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        currentPlaybackCancellation = playbackCancellation;
        Process? piperProcess = null;
        bool hasStartedPlaying = false;
        try
        {
            piperProcess = TakePreparedProcess() ?? StartPiperProcess();
            Process activeProcess = piperProcess;
            Task<string> standardErrorTask = activeProcess.StandardError.ReadToEndAsync(playbackCancellation.Token);
            Task writingTask = WriteSentencesAsync(activeProcess, sentences, playbackCancellation.Token);

            BufferedWaveProvider audioQueue = new(new WaveFormat(ReadSampleRate(), 16, 1))
            {
                BufferDuration = TimeSpan.FromMinutes(5),
                DiscardOnBufferOverflow = true
            };
            using WaveOutEvent audioOutput = new();
            audioOutput.Init(audioQueue);

            byte[] audioChunk = new byte[16_384];
            int chunkLength;
            while ((chunkLength = await activeProcess.StandardOutput.BaseStream.ReadAsync(audioChunk, playbackCancellation.Token)) > 0)
            {
                audioQueue.AddSamples(audioChunk, 0, chunkLength);
                if (!hasStartedPlaying)
                {
                    hasStartedPlaying = true;
                    PlaybackStarted?.Invoke(this, EventArgs.Empty);
                    audioOutput.Play();
                }
            }

            await writingTask;
            while (audioQueue.BufferedDuration > TimeSpan.Zero)
            {
                await Task.Delay(50, playbackCancellation.Token);
            }

            if (hasStartedPlaying)
            {
                // The sound card still holds the last fraction of a second.
                await Task.Delay(audioOutput.DesiredLatency, playbackCancellation.Token);
            }
            else if (await standardErrorTask is { Length: > 0 } standardErrorText)
            {
                throw new InvalidOperationException($"Piper produced no speech. {standardErrorText}".Trim());
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // StopAsync ended this playback on purpose.
        }
        finally
        {
            currentPlaybackCancellation = null;
            if (piperProcess is not null)
            {
                KillAndDispose(piperProcess);
            }

            if (hasStartedPlaying)
            {
                PlaybackCompleted?.Invoke(this, EventArgs.Empty);
            }

            PrepareNextProcess();
            playbackLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            currentPlaybackCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It finished on its own.
        }

        await playbackLock.WaitAsync(cancellationToken);
        playbackLock.Release();
    }

    public void Dispose()
    {
        lock (preparedProcessLock)
        {
            isDisposed = true;
            if (preparedProcess is not null)
            {
                KillAndDispose(preparedProcess);
                preparedProcess = null;
            }
        }
    }

    private static async IAsyncEnumerable<string> ToSentenceStream(string text)
    {
        await Task.CompletedTask;
        yield return text;
    }

    private static async Task WriteSentencesAsync(Process piperProcess, IAsyncEnumerable<string> sentences, CancellationToken cancellationToken)
    {
        await using StreamWriter standardInput = piperProcess.StandardInput;
        await foreach (string sentence in sentences.WithCancellation(cancellationToken))
        {
            // A line break would end the sentence early.
            await standardInput.WriteLineAsync(sentence.ReplaceLineEndings(" ").AsMemory(), cancellationToken);
            await standardInput.FlushAsync(cancellationToken);
        }
    }

    private void PrepareNextProcess()
    {
        _ = Task.Run(() =>
        {
            try
            {
                lock (preparedProcessLock)
                {
                    if (!isDisposed && preparedProcess is null)
                    {
                        RequireConfiguredFiles();
                        preparedProcess = StartPiperProcess();
                    }
                }
            }
            catch (Exception exception)
            {
                // Only a speed-up. Speaking reports any real problem.
                ClickyWindowsLogger.Log($"PiperSpeechPlaybackClient: could not prepare Piper: {exception.Message}");
            }
        });
    }

    private Process? TakePreparedProcess()
    {
        lock (preparedProcessLock)
        {
            Process? takenProcess = preparedProcess;
            preparedProcess = null;
            if (takenProcess is { HasExited: true })
            {
                KillAndDispose(takenProcess);
                return null;
            }

            return takenProcess;
        }
    }

    private Process StartPiperProcess()
    {
        UTF8Encoding utf8WithoutByteOrderMark = new(encoderShouldEmitUTF8Identifier: false);
        ProcessStartInfo startInfo = new()
        {
            FileName = localRuntimeOptions.PiperExecutablePath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8WithoutByteOrderMark,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("--model");
        startInfo.ArgumentList.Add(localRuntimeOptions.PiperModelPath);
        startInfo.ArgumentList.Add("--output-raw");
        if (localRuntimeOptions.PiperSpeakerId is int speakerId)
        {
            startInfo.ArgumentList.Add("--speaker");
            startInfo.ArgumentList.Add(speakerId.ToString());
        }

        // Without this, Python reads curly quotes and accents as the wrong characters.
        startInfo.Environment["PYTHONUTF8"] = "1";

        return Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start Piper.");
    }

    private int ReadSampleRate()
    {
        const int DefaultSampleRate = 22_050;
        string voiceConfigurationPath = localRuntimeOptions.PiperModelPath + ".json";
        if (!File.Exists(voiceConfigurationPath))
        {
            return DefaultSampleRate;
        }

        using JsonDocument voiceConfiguration = JsonDocument.Parse(File.ReadAllText(voiceConfigurationPath));
        return voiceConfiguration.RootElement.GetProperty("audio").GetProperty("sample_rate").GetInt32();
    }

    private void RequireConfiguredFiles()
    {
        if (!File.Exists(localRuntimeOptions.PiperExecutablePath))
        {
            throw new InvalidOperationException("Piper executable path is not configured or does not exist.");
        }

        if (!File.Exists(localRuntimeOptions.PiperModelPath))
        {
            throw new InvalidOperationException("Piper model path is not configured or does not exist.");
        }
    }

    private static void KillAndDispose(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // It exited between the check and the kill.
        }

        process.Dispose();
    }
}
