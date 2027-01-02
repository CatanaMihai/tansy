using System.Diagnostics;
using System.IO;
using System.Text;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using NAudio.Wave;

namespace Tansy.Windows.Services.Audio;

// Plays a voice program that turns each line it receives into raw audio as soon as it arrives.
// Loading a voice takes a second or more, so one process is started ahead of time and left
// waiting for the next thing to say.
public abstract class VoiceProcessPlaybackClient : ISpeechPlaybackClient, IDisposable
{
    private readonly bool startsAhead;
    private readonly SemaphoreSlim playbackLock = new(1, 1);
    private readonly object preparedProcessLock = new();
    private Process? preparedProcess;
    private CancellationTokenSource? currentPlaybackCancellation;
    private bool isDisposed;

    public event EventHandler? PlaybackStarted;
    public event EventHandler? PlaybackCompleted;
    public event Action<int>? CharactersSpoken;

    protected VoiceProcessPlaybackClient(bool initializedStartsAhead)
    {
        startsAhead = initializedStartsAhead;
    }

    protected abstract string VoiceName { get; }
    // Throws an explanation when something the voice needs is missing.
    protected abstract void RequireConfiguredFiles();
    protected abstract ProcessStartInfo CreateStartInfo();
    protected abstract int ReadSampleRate();

    public Task SpeakTextAsync(string text, CancellationToken cancellationToken) =>
        SpeakSentencesAsync(ToSentenceStream(text), cancellationToken);

    public async Task SpeakSentencesAsync(IAsyncEnumerable<string> sentences, CancellationToken cancellationToken)
    {
        RequireConfiguredFiles();
        await playbackLock.WaitAsync(cancellationToken);
        using CancellationTokenSource playbackCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        currentPlaybackCancellation = playbackCancellation;
        Process? voiceProcess = null;
        bool hasStartedPlaying = false;
        try
        {
            voiceProcess = TakePreparedProcess() ?? StartVoiceProcess();
            Process activeProcess = voiceProcess;
            SpokenTextTracker tracker = new(ReadSampleRate() * 2);
            Task<string> standardErrorTask = ReadMessagesAsync(activeProcess, tracker, playbackCancellation.Token);
            Task writingTask = WriteSentencesAsync(activeProcess, sentences, tracker, playbackCancellation.Token);

            BufferedWaveProvider audioQueue = new(new WaveFormat(ReadSampleRate(), 16, 1))
            {
                BufferDuration = TimeSpan.FromMinutes(5),
                DiscardOnBufferOverflow = true
            };
            using WaveOutEvent audioOutput = new();
            audioOutput.Init(audioQueue);

            long receivedByteCount = 0;
            using System.Threading.Timer progressTimer = new(_ =>
            {
                long playedByteCount = Interlocked.Read(ref receivedByteCount) - audioQueue.BufferedBytes;
                if (playedByteCount > 0)
                {
                    CharactersSpoken?.Invoke(tracker.CountCharacters(playedByteCount));
                }
            }, null, 100, 100);

            byte[] audioChunk = new byte[16_384];
            int chunkLength;
            while ((chunkLength = await activeProcess.StandardOutput.BaseStream.ReadAsync(audioChunk, playbackCancellation.Token)) > 0)
            {
                audioQueue.AddSamples(audioChunk, 0, chunkLength);
                Interlocked.Add(ref receivedByteCount, chunkLength);
                if (!hasStartedPlaying)
                {
                    hasStartedPlaying = true;
                    PlaybackStarted?.Invoke(this, EventArgs.Empty);
                    audioOutput.Play();
                }
            }

            await writingTask;
            await activeProcess.WaitForExitAsync(playbackCancellation.Token);
            if (activeProcess.ExitCode != 0)
            {
                throw new InvalidOperationException($"{VoiceName} stopped early. {await standardErrorTask}".Trim());
            }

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
                throw new InvalidOperationException($"{VoiceName} produced no speech. {standardErrorText}".Trim());
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // StopAsync ended this playback on purpose.
        }
        finally
        {
            currentPlaybackCancellation = null;
            if (voiceProcess is not null)
            {
                KillAndDispose(voiceProcess);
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

    private static async Task<string> ReadMessagesAsync(Process voiceProcess, SpokenTextTracker tracker, CancellationToken cancellationToken)
    {
        StringBuilder messages = new();
        while (await voiceProcess.StandardError.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!tracker.ReadReport(line))
            {
                messages.AppendLine(line);
            }
        }
        return messages.ToString();
    }

    private static async Task WriteSentencesAsync(Process voiceProcess, IAsyncEnumerable<string> sentences, SpokenTextTracker tracker, CancellationToken cancellationToken)
    {
        await using StreamWriter standardInput = voiceProcess.StandardInput;
        await foreach (string sentence in sentences.WithCancellation(cancellationToken))
        {
            tracker.AddSentence(sentence.Length);
            // A line break would end the sentence early.
            await standardInput.WriteLineAsync(sentence.ReplaceLineEndings(" ").AsMemory(), cancellationToken);
            await standardInput.FlushAsync(cancellationToken);
        }
    }

    protected void PrepareNextProcess()
    {
        if (!startsAhead)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                lock (preparedProcessLock)
                {
                    if (!isDisposed && preparedProcess is null)
                    {
                        RequireConfiguredFiles();
                        preparedProcess = StartVoiceProcess();
                    }
                }
            }
            catch (Exception exception)
            {
                // Only a speed-up. Speaking reports any real problem.
                TansyWindowsLogger.Log($"VoiceProcessPlaybackClient: could not prepare {VoiceName}: {exception.Message}");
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

    private Process StartVoiceProcess()
    {
        ProcessStartInfo startInfo = CreateStartInfo();
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        // Without this, Python reads curly quotes and accents as the wrong characters.
        startInfo.Environment["PYTHONUTF8"] = "1";
        return Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start {VoiceName}.");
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
