using System.Diagnostics;
using System.Globalization;
using System.IO;
using Tansy.Windows.Configuration;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Speech;

// A second opinion from Whisper on whether a sound really was the wake word. The Windows
// recognizer only chooses from a short list of phrases, so singing can come out as "tansy".
public sealed class WakeWordVerifier
{
    private static readonly TimeSpan LongestCheck = TimeSpan.FromSeconds(3);
    // Whisper normally looks at 30 seconds of sound. This is about 10, and takes under half a second.
    // With 5 it broke down on a lone short word and wrote "T and T and T".
    private const string AudioContextSize = "512";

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
    public async Task<string?> TranscribeAsync(byte[] waveFile, string wakeWord)
    {
        string recordingPath = Path.Combine(Path.GetTempPath(), $"tansy-wake-{Guid.NewGuid():N}.wav");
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
            // The prompt tells Whisper how the name is spelled. It would hear the name in plain noise
            // too, so only ask about sounds the Windows recognizer already took for it.
            foreach (string argument in (string[])["-m", modelPath, "-f", recordingPath, "-nt", "-np", "-sns", "-ac", AudioContextSize, "-bs", "1", "-bo", "1", "-nf", "-t", "8", "--prompt", $"Hey {CultureInfo.InvariantCulture.TextInfo.ToTitleCase(wakeWord)}."])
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
            TansyWindowsLogger.Log($"WakeWordVerifier: could not check: {exception.Message}");
            return null;
        }
        finally
        {
            StopAndClean(whisper, recordingPath);
        }
    }

    // "Tansy" also comes back as "Tanzy" or "Tanzi", so z counts as s and the last letter is free.
    public static bool SoundsLikeWakeWord(string transcript, string wakeWord)
    {
        string beginning = Simplify(wakeWord.Length > 4 ? wakeWord[..^1] : wakeWord);
        string words = " " + Simplify(transcript);
        return words.Contains(" " + beginning, StringComparison.Ordinal);
    }

    private static string Simplify(string text) =>
        new(text.ToLowerInvariant().Replace('z', 's').Select(letter => char.IsLetterOrDigit(letter) ? letter : ' ').ToArray());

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
