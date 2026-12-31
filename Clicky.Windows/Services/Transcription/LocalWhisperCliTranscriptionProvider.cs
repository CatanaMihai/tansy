using System.Diagnostics;
using System.IO;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using NAudio.Wave;
using System.Text.RegularExpressions;

namespace Clicky.Windows.Services.Transcription;

public sealed class LocalWhisperCliTranscriptionProvider : ITranscriptionProvider
{
    private readonly LocalRuntimeOptions localRuntimeOptions;

    // Whisper describes sounds in brackets, for example "[typing sounds]" or "(coughing)".
    private static readonly Regex SoundDescriptionPattern = new(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|♪", RegexOptions.Compiled);

    private WaveInEvent? microphoneCapture;
    private WaveFileWriter? waveFileWriter;
    private string? activeWaveFilePath;

    // Loudness is on the 16-bit sample scale: quiet rooms peak below 100, speech above 1000.
    private const int MinimumSpeechPeakAmplitude = 500;
    private const int SpeechToBackgroundNoiseRatio = 3;
    private int quietestPeakAmplitude = int.MaxValue;
    private int consecutiveSpeechBufferCount;
    private int totalSpeechBufferCount;

    private static readonly WaveFormat RecordingFormat = new(16_000, 16, 1);
    private const int QuietBuffersBeforeEarlyTranscription = 5;
    private readonly MemoryStream recordedAudioSoFar = new();
    private int quietBufferCount;
    private Task<string>? earlyTranscriptionTask;
    private CancellationTokenSource? earlyTranscriptionCancellation;

    public event EventHandler<string>? PartialTranscriptUpdated;

    public LocalWhisperCliTranscriptionProvider(LocalRuntimeOptions initializedLocalRuntimeOptions)
    {
        localRuntimeOptions = initializedLocalRuntimeOptions;
    }

    public Task StartStreamingSessionAsync(CancellationToken cancellationToken)
    {
        ClickyWindowsLogger.Log("LocalWhisperCliTranscriptionProvider: starting local recording session.");

        if (string.IsNullOrWhiteSpace(localRuntimeOptions.WhisperExecutablePath) || !File.Exists(localRuntimeOptions.WhisperExecutablePath))
        {
            throw new InvalidOperationException("Local Whisper executable path is missing or invalid.");
        }

        if (string.IsNullOrWhiteSpace(localRuntimeOptions.WhisperModelPath) || !File.Exists(localRuntimeOptions.WhisperModelPath))
        {
            throw new InvalidOperationException("Local Whisper model path is missing or invalid.");
        }

        string tempWaveFilePath = Path.Combine(Path.GetTempPath(), $"clicky-whisper-{Guid.NewGuid():N}.wav");
        activeWaveFilePath = tempWaveFilePath;

        microphoneCapture = new WaveInEvent
        {
            WaveFormat = RecordingFormat,
            BufferMilliseconds = 100,
            NumberOfBuffers = 3
        };

        quietestPeakAmplitude = int.MaxValue;
        consecutiveSpeechBufferCount = 0;
        totalSpeechBufferCount = 0;
        quietBufferCount = 0;
        recordedAudioSoFar.SetLength(0);
        DiscardEarlyTranscription();
        waveFileWriter = new WaveFileWriter(tempWaveFilePath, microphoneCapture.WaveFormat);

        microphoneCapture.DataAvailable += HandleMicrophoneDataAvailable;
        microphoneCapture.StartRecording();

        PartialTranscriptUpdated?.Invoke(this, "Recording locally for Whisper...");
        return Task.CompletedTask;
    }

    public async Task<FinalTranscriptResult> StopStreamingSessionAsync(CancellationToken cancellationToken)
    {
        ClickyWindowsLogger.Log("LocalWhisperCliTranscriptionProvider: stopping recording and running whisper-cli.");
        StopRecording();

        string? recordedWaveFilePath = activeWaveFilePath;
        activeWaveFilePath = null;
        if (string.IsNullOrWhiteSpace(recordedWaveFilePath) || !File.Exists(recordedWaveFilePath))
        {
            return new FinalTranscriptResult { Text = "" };
        }

        try
        {
            string transcriptionText = await TakeEarlyTranscriptAsync(cancellationToken)
                ?? await TranscribeFileAsync(recordedWaveFilePath, cancellationToken);
            ClickyWindowsLogger.Log(
                $"LocalWhisperCliTranscriptionProvider: whisper-cli completed. transcript='{transcriptionText}'.");

            return new FinalTranscriptResult
            {
                Text = transcriptionText,
                RawText = transcriptionText,
                Confidence = EstimateConfidence(transcriptionText),
                Alternatives = []
            };
        }
        finally
        {
            TryDeleteFile(recordedWaveFilePath);
        }
    }

    // Recognition takes a couple of seconds, so it starts at the first pause instead of waiting
    // until the user has clearly finished. If they carry on talking, that attempt is thrown away.
    private void StartEarlyTranscription()
    {
        byte[] recordedAudio = recordedAudioSoFar.ToArray();
        CancellationTokenSource cancellation = new();
        earlyTranscriptionCancellation = cancellation;
        earlyTranscriptionTask = Task.Run(async () =>
        {
            string snapshotPath = Path.Combine(Path.GetTempPath(), $"clicky-whisper-{Guid.NewGuid():N}.wav");
            try
            {
                using (WaveFileWriter snapshotWriter = new(snapshotPath, RecordingFormat))
                {
                    snapshotWriter.Write(recordedAudio, 0, recordedAudio.Length);
                }

                return await TranscribeFileAsync(snapshotPath, cancellation.Token);
            }
            finally
            {
                TryDeleteFile(snapshotPath);
            }
        });
    }

    private void DiscardEarlyTranscription()
    {
        earlyTranscriptionCancellation?.Cancel();
        earlyTranscriptionCancellation = null;
        // Observe the cancellation so it is not reported as an unhandled error.
        _ = earlyTranscriptionTask?.ContinueWith(task => _ = task.Exception, TaskScheduler.Default);
        earlyTranscriptionTask = null;
    }

    private async Task<string?> TakeEarlyTranscriptAsync(CancellationToken cancellationToken)
    {
        Task<string>? earlyTask = earlyTranscriptionTask;
        if (earlyTask is null)
        {
            return null;
        }

        try
        {
            string transcript = await earlyTask.WaitAsync(cancellationToken);
            earlyTranscriptionTask = null;
            earlyTranscriptionCancellation = null;
            return transcript;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            ClickyWindowsLogger.LogException("LocalWhisperCliTranscriptionProvider.TakeEarlyTranscriptAsync", exception);
            DiscardEarlyTranscription();
            return null;
        }
        catch (OperationCanceledException)
        {
            DiscardEarlyTranscription();
            throw;
        }
    }

    private async Task<string> TranscribeFileAsync(string waveFilePath, CancellationToken cancellationToken)
    {
        string outputBasePath = Path.Combine(Path.GetTempPath(), $"clicky-whisper-output-{Guid.NewGuid():N}");
        string outputTextPath = $"{outputBasePath}.txt";
        using Process whisperProcess = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = localRuntimeOptions.WhisperExecutablePath,
                Arguments = BuildWhisperArguments(waveFilePath, outputBasePath),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        whisperProcess.Start();
        try
        {
            Task<string> standardOutputTask = whisperProcess.StandardOutput.ReadToEndAsync(cancellationToken);
            string whisperStandardErrorText = await whisperProcess.StandardError.ReadToEndAsync(cancellationToken);
            string standardOutputText = await standardOutputTask;
            await whisperProcess.WaitForExitAsync(cancellationToken);
            if (whisperProcess.ExitCode != 0)
            {
                ClickyWindowsLogger.Log(
                    $"LocalWhisperCliTranscriptionProvider: whisper-cli exit code {whisperProcess.ExitCode}. stderr: {whisperStandardErrorText}");
                throw new InvalidOperationException(
                    $"whisper-cli failed with exit code {whisperProcess.ExitCode}. Check the configured executable/model paths.");
            }

            string transcriptionText = File.Exists(outputTextPath)
                ? await File.ReadAllTextAsync(outputTextPath, cancellationToken)
                : standardOutputText;
            transcriptionText = SoundDescriptionPattern.Replace(transcriptionText, " ").Trim();
            return transcriptionText.Any(char.IsLetterOrDigit) ? transcriptionText : "";
        }
        catch (OperationCanceledException)
        {
            try
            {
                whisperProcess.Kill();
            }
            catch (InvalidOperationException)
            {
                // It had already finished.
            }

            throw;
        }
        finally
        {
            TryDeleteFile(outputTextPath);
        }
    }

    public Task CancelStreamingSessionAsync(CancellationToken cancellationToken)
    {
        StopRecording();
        DiscardEarlyTranscription();

        if (!string.IsNullOrWhiteSpace(activeWaveFilePath))
        {
            TryDeleteFile(activeWaveFilePath);
            activeWaveFilePath = null;
        }

        return Task.CompletedTask;
    }

    private void HandleMicrophoneDataAvailable(object? sender, WaveInEventArgs e)
    {
        try
        {
            waveFileWriter?.Write(e.Buffer, 0, e.BytesRecorded);
            waveFileWriter?.Flush();
            recordedAudioSoFar.Write(e.Buffer, 0, e.BytesRecorded);
            ReportSpeechActivity(e.Buffer, e.BytesRecorded);
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("LocalWhisperCliTranscriptionProvider.HandleMicrophoneDataAvailable", exception);
            throw;
        }
    }

    // Whisper only transcribes after recording stops, but hands-free mode decides that the user
    // has finished by watching for transcript updates to pause. Reporting a changing status
    // while speech is audible gives it that signal.
    private void ReportSpeechActivity(byte[] audioBuffer, int recordedByteCount)
    {
        int peakAmplitude = 0;
        for (int byteIndex = 0; byteIndex + 1 < recordedByteCount; byteIndex += 2)
        {
            peakAmplitude = Math.Max(peakAmplitude, Math.Abs((int)BitConverter.ToInt16(audioBuffer, byteIndex)));
        }

        quietestPeakAmplitude = Math.Min(quietestPeakAmplitude, peakAmplitude);
        int speechThreshold = Math.Max(MinimumSpeechPeakAmplitude, quietestPeakAmplitude * SpeechToBackgroundNoiseRatio);
        if (peakAmplitude < speechThreshold)
        {
            consecutiveSpeechBufferCount = 0;
            quietBufferCount += 1;
            if (totalSpeechBufferCount > 0 && quietBufferCount == QuietBuffersBeforeEarlyTranscription)
            {
                StartEarlyTranscription();
            }

            return;
        }

        quietBufferCount = 0;
        DiscardEarlyTranscription();

        // Two loud buffers in a row, so a single click or key press does not count as speech.
        consecutiveSpeechBufferCount += 1;
        if (consecutiveSpeechBufferCount >= 2)
        {
            totalSpeechBufferCount += 1;
            PartialTranscriptUpdated?.Invoke(this, $"Hearing you... ({totalSpeechBufferCount / 10.0:0.0}s)");
        }
    }

    private void StopRecording()
    {
        if (microphoneCapture is not null)
        {
            microphoneCapture.DataAvailable -= HandleMicrophoneDataAvailable;
            try
            {
                microphoneCapture.StopRecording();
            }
            catch
            {
            }

            microphoneCapture.Dispose();
            microphoneCapture = null;
        }

        waveFileWriter?.Dispose();
        waveFileWriter = null;
    }

    // Do not add --prompt with example words. Whisper repeats them back when it hears noise, and
    // Clicky then acts on requests nobody made.
    private string BuildWhisperArguments(string waveFilePath, string outputBasePath)
    {
        string escapedModelPath = $"\"{localRuntimeOptions.WhisperModelPath}\"";
        string escapedWaveFilePath = $"\"{waveFilePath}\"";
        string escapedOutputBasePath = $"\"{outputBasePath}\"";

        return $"-m {escapedModelPath} -f {escapedWaveFilePath} -of {escapedOutputBasePath} -otxt -l {localRuntimeOptions.WhisperLanguage} -nt -sns -t {Math.Clamp(Environment.ProcessorCount / 2, 4, 8)}";
    }

    private static void TryDeleteFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
        }
    }

    // whisper-cli gives no useful confidence. Short answers such as "yes" or "B" are as valid as
    // long ones, so only silence counts as uncertain.
    private static double EstimateConfidence(string transcriptionText) =>
        string.IsNullOrWhiteSpace(transcriptionText) ? 0.1 : 0.8;
}
