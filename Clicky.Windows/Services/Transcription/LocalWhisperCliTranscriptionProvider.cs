using System.Diagnostics;
using System.IO;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using NAudio.Wave;

namespace Clicky.Windows.Services.Transcription;

public sealed class LocalWhisperCliTranscriptionProvider : ITranscriptionProvider
{
    private readonly LocalRuntimeOptions localRuntimeOptions;

    private WaveInEvent? microphoneCapture;
    private WaveFileWriter? waveFileWriter;
    private string? activeWaveFilePath;

    // Loudness is on the 16-bit sample scale: quiet rooms peak below 100, speech above 1000.
    private const int MinimumSpeechPeakAmplitude = 500;
    private const int SpeechToBackgroundNoiseRatio = 3;
    private int quietestPeakAmplitude = int.MaxValue;
    private int consecutiveSpeechBufferCount;
    private int totalSpeechBufferCount;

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
            WaveFormat = new WaveFormat(16_000, 16, 1),
            BufferMilliseconds = 100,
            NumberOfBuffers = 3
        };

        quietestPeakAmplitude = int.MaxValue;
        consecutiveSpeechBufferCount = 0;
        totalSpeechBufferCount = 0;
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

        if (string.IsNullOrWhiteSpace(activeWaveFilePath) || !File.Exists(activeWaveFilePath))
        {
            return new FinalTranscriptResult { Text = "" };
        }

        string outputBasePath = Path.Combine(Path.GetTempPath(), $"clicky-whisper-output-{Guid.NewGuid():N}");
        string outputTextPath = $"{outputBasePath}.txt";

        ProcessStartInfo processStartInfo = new()
        {
            FileName = localRuntimeOptions.WhisperExecutablePath,
            Arguments = BuildWhisperArguments(activeWaveFilePath, outputBasePath),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using Process whisperProcess = new()
        {
            StartInfo = processStartInfo
        };

        whisperProcess.Start();
        string whisperStandardErrorText = await whisperProcess.StandardError.ReadToEndAsync(cancellationToken);
        await whisperProcess.WaitForExitAsync(cancellationToken);

        string transcriptionText = "";
        if (File.Exists(outputTextPath))
        {
            transcriptionText = (await File.ReadAllTextAsync(outputTextPath, cancellationToken)).Trim();
        }
        else
        {
            transcriptionText = (await whisperProcess.StandardOutput.ReadToEndAsync(cancellationToken)).Trim();
        }

        if (whisperProcess.ExitCode != 0)
        {
            ClickyWindowsLogger.Log(
                $"LocalWhisperCliTranscriptionProvider: whisper-cli exit code {whisperProcess.ExitCode}. stderr: {whisperStandardErrorText}");
            throw new InvalidOperationException(
                $"whisper-cli failed with exit code {whisperProcess.ExitCode}. Check the configured executable/model paths.");
        }

        ClickyWindowsLogger.Log(
            $"LocalWhisperCliTranscriptionProvider: whisper-cli completed. transcript length={transcriptionText.Length}.");

        TryDeleteFile(activeWaveFilePath);
        TryDeleteFile(outputTextPath);
        activeWaveFilePath = null;

        return new FinalTranscriptResult
        {
            Text = transcriptionText,
            RawText = transcriptionText,
            Confidence = EstimateConfidence(transcriptionText),
            Alternatives = []
        };
    }

    public Task CancelStreamingSessionAsync(CancellationToken cancellationToken)
    {
        StopRecording();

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
            return;
        }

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

    private string BuildWhisperArguments(string waveFilePath, string outputBasePath)
    {
        string escapedModelPath = $"\"{localRuntimeOptions.WhisperModelPath}\"";
        string escapedWaveFilePath = $"\"{waveFilePath}\"";
        string escapedOutputBasePath = $"\"{outputBasePath}\"";

        return $"-m {escapedModelPath} -f {escapedWaveFilePath} -of {escapedOutputBasePath} -otxt -l {localRuntimeOptions.WhisperLanguage} -nt";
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

    private static double EstimateConfidence(string transcriptionText)
    {
        string normalizedTranscript = transcriptionText.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalizedTranscript))
        {
            return 0.1;
        }

        if (normalizedTranscript.Length < 4)
        {
            return 0.35;
        }

        string[] explicitActionHints =
        [
            "open", "launch", "start", "bring", "focus", "move", "minimize", "maximize",
            "close", "type", "write", "play", "pause", "volume", "mute", "unmute",
            "youtube", "browser", "brave", "chrome", "edge", "notepad", "word"
        ];

        bool containsExplicitActionHint = explicitActionHints.Any(normalizedTranscript.Contains);
        if (containsExplicitActionHint)
        {
            return 0.72;
        }

        if (normalizedTranscript.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3)
        {
            return 0.64;
        }

        return 0.58;
    }
}
