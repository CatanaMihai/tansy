using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Tansy.Windows.Configuration;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Services.Audio;

namespace Tansy.Windows.Services.Speech;

// A second opinion from Whisper on whether a sound really was the wake word. The detectors are
// set to notice even a faint call, so they also react to other words.
public sealed class WakeWordVerifier : IDisposable
{
    private static readonly TimeSpan LongestCheck = TimeSpan.FromSeconds(3);
    private const double SecondsOfRoomNoiseAround = 0.3;

    private static readonly Regex LooksLikeJarvisPattern = new(@"\bj[aeo]\w*[vs]", RegexOptions.Compiled);

    private readonly WhisperTranscriber transcriber;

    public WakeWordVerifier(LocalRuntimeOptions options)
    {
        // The base model is quick and good enough for one word.
        string baseModelPath = Path.Combine(Path.GetDirectoryName(options.WhisperModelPath) ?? "", "ggml-base.en.bin");
        transcriber = new WhisperTranscriber(
            options.WhisperExecutablePath,
            File.Exists(baseModelPath) ? baseModelPath : options.WhisperModelPath,
            options.WhisperLanguage);
    }

    public bool IsAvailable => transcriber.IsAvailable;

    public void Prepare() => transcriber.Prepare();

    // What Whisper hears in the recording, or null when it could not tell.
    public Task<string?> TranscribeAsync(short[] samples, string wakeWord) =>
        TranscribeWithPromptAsync(samples, CreatePrompt(wakeWord));

    // Without being told the name, Whisper often writes "Java's" or "Jovis" for a real "Jarvis", so
    // anything that close counts. Words with no such likeness were never the name.
    public async Task<bool> HearsNameWithoutHintAsync(short[] samples, string wakeWord)
    {
        string? transcript = await TranscribeWithPromptAsync(samples, "");
        return transcript is not null
            && (SoundsLikeWakeWord(transcript, wakeWord) || (wakeWord == "jarvis" && LooksLikeJarvisPattern.IsMatch(Simplify(transcript))));
    }

    private async Task<string?> TranscribeWithPromptAsync(short[] samples, string prompt)
    {
        using CancellationTokenSource timeLimit = new(LongestCheck);
        try
        {
            return await transcriber.TranscribeAsync(
                WaveAudio.ToWaveFile(samples, SecondsOfRoomNoiseAround),
                prompt,
                timeLimit.Token);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.Log($"WakeWordVerifier: could not check: {exception.Message}");
            return null;
        }
    }

    // Without a prompt Whisper wrote "Jovis" or "Java" for almost every second "Jarvis" in noise. A
    // prompt with only the name makes it hear the name in other words too, so words that sound
    // like it are offered as well where they are known.
    private static string CreatePrompt(string wakeWord)
    {
        string name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(wakeWord);
        return wakeWord == "jarvis"
            ? "Jarvis, Harvest, service, Travis, just this, Jarvis."
            : $"{name}, play some music. {name}, stop. {name}?";
    }

    // "Tansy" also comes back as "Tanzy" or "Tanzi", so z counts as s and the last letter is free.
    public static bool SoundsLikeWakeWord(string transcript, string wakeWord) =>
        CreatePattern(wakeWord).IsMatch(Simplify(transcript));

    // "Hey Jarvis, pause the music" becomes "pause the music". Anything said just before the wake
    // word was not for the assistant.
    public static string RemoveWakeWord(string transcript, string wakeWord)
    {
        const int LongestLeadIn = 40;
        Match call = CreatePattern(wakeWord).Match(Simplify(transcript));
        return call.Success && call.Index <= LongestLeadIn
            ? transcript[(call.Index + call.Length)..].TrimStart(' ', ',', '.', '!', '?', '-', ';', ':')
            : transcript;
    }

    private static Regex CreatePattern(string wakeWord) =>
        new($@"\b{Regex.Escape(Simplify(wakeWord.Length > 4 ? wakeWord[..^1] : wakeWord))}\w*('s\b)?");

    // Keeps the length, so positions still match the original.
    private static string Simplify(string text) => text.ToLowerInvariant().Replace('z', 's');

    public void Dispose() => transcriber.Dispose();
}
