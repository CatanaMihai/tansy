using System.Diagnostics;
using System.IO;
using Clicky.Windows.Configuration;
using Clicky.Windows.Infrastructure;

namespace Clicky.Windows.Services.Speech;

// A second opinion from Whisper on whether a sound really was the wake word. The Windows
// recognizer only chooses from a short list of phrases, so singing can come out as "clicky".
public sealed class WakeWordVerifier
{
    private static readonly TimeSpan LongestCheck = TimeSpan.FromSeconds(3);
    // Whisper normally looks at 30 seconds of sound. This is about 5, and takes a third of a second.
    private const string AudioContextSize = "256";

    private readonly string whisperPath;
    private readonly string modelPath;

    public WakeWordVerifier(LocalRuntimeOptions options)
    {
        whisperPath = options.WhisperExecutablePath;
        // The base model is quick and good enough for one word.
        string baseModelPath = Path.Combine(Path.GetDirectoryName(options.WhisperModelPath) ?? "", "ggml-base.en.bin");
        modelPath = File.Exists(baseModelPath) ? baseModelPath : options.WhisperModelPath;
    }

    public bool IsAvailable => File.Exists(whisperPath) && File.Exists(modelPath);

    // What Whisper hears in the recording, or null when it could not tell.
    public async Task<string?> TranscribeAsync(byte[] waveFile)
    {
        string recordingPath = Path.Combine(Path.GetTempPath(), $"clicky-wake-{Guid.NewGuid():N}.wav");
        using CancellationTokenSource timeLimit = new(LongestCheck);
        using Process whisper = new();
        try
        {
            await File.WriteAllBytesAsync(recordingPath, waveFile, timeLimit.Token);
            whisper.StartInfo = new ProcessStartInfo(whisperPath)
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            // One guess without retries (-bs, -bo, -nf). Retrying sometimes took 1.5 seconds.
            // No --prompt with the wake word: Whisper would then hear it in plain noise.
            foreach (string argument in (string[])["-m", modelPath, "-f", recordingPath, "-nt", "-np", "-sns", "-ac", AudioContextSize, "-bs", "1", "-bo", "1", "-nf", "-t", "8"])
            {
                whisper.StartInfo.ArgumentList.Add(argument);
            }

            whisper.Start();
            string transcript = await whisper.StandardOutput.ReadToEndAsync(timeLimit.Token);
            await whisper.WaitForExitAsync(timeLimit.Token);
            return whisper.ExitCode == 0 ? transcript.ReplaceLineEndings(" ").Trim() : null;
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.Log($"WakeWordVerifier: could not check: {exception.Message}");
            return null;
        }
        finally
        {
            StopAndClean(whisper, recordingPath);
        }
    }

    // "Clicky" also comes back as "Clicking" or "Click it", so all but its last letter has to match.
    public static bool SoundsLikeWakeWord(string transcript, string wakeWord)
    {
        string beginning = wakeWord.Length > 4 ? wakeWord[..^1] : wakeWord;
        string words = " " + new string(transcript.ToLowerInvariant().Select(letter => char.IsLetterOrDigit(letter) ? letter : ' ').ToArray());
        return words.Contains(" " + beginning, StringComparison.Ordinal);
    }

    private static void StopAndClean(Process whisper, string recordingPath)
    {
        try
        {
            if (!whisper.HasExited)
            {
                whisper.Kill();
                whisper.WaitForExit(500);
            }
        }
        catch (InvalidOperationException)
        {
            // It never started.
        }

        try
        {
            File.Delete(recordingPath);
        }
        catch (IOException)
        {
            // The temporary folder is cleaned by Windows.
        }
    }
}
