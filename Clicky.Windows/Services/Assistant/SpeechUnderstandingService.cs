using System.Text.RegularExpressions;
using Clicky.Windows.Contracts;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Services.Assistant;

public sealed class SpeechUnderstandingService : ISpeechUnderstandingService
{
    private static readonly string[] KnownApps =
    [
        "notepad", "word", "excel", "powerpoint", "brave", "chrome", "edge", "firefox",
        "spotify", "apple music", "music", "youtube", "calculator", "explorer",
        "visual studio", "vs code", "settings", "paint", "task manager"
    ];

    public SpeechUnderstandingResult UnderstandTranscript(
        FinalTranscriptResult finalTranscriptResult,
        TaskMemory taskMemory,
        LongTermMemory longTermMemory)
    {
        string rawTranscript = finalTranscriptResult.RawText.Trim();
        string normalizedTranscript = NormalizeTranscript(rawTranscript, longTermMemory);
        List<string> likelyMentionedApps = ExtractLikelyMentionedApps(normalizedTranscript, longTermMemory);
        bool reusesTaskContext = RefersToExistingContext(normalizedTranscript);
        bool looksActionable = LooksActionable(normalizedTranscript, likelyMentionedApps, reusesTaskContext);
        bool isLikelyAmbientAudio = IsLikelyAmbientAudio(normalizedTranscript, looksActionable);

        double confidence = finalTranscriptResult.Confidence;
        if (confidence <= 0)
        {
            confidence = EstimateConfidence(normalizedTranscript);
        }
        else
        {
            confidence = ApplyIntentAwareConfidenceAdjustment(confidence, normalizedTranscript, taskMemory, likelyMentionedApps);
        }

        List<string> alternatives = BuildAlternatives(normalizedTranscript, longTermMemory);
        string interpretedIntentSummary = BuildIntentSummary(normalizedTranscript, taskMemory, likelyMentionedApps);

        return new SpeechUnderstandingResult
        {
            RawTranscript = rawTranscript,
            NormalizedTranscript = normalizedTranscript,
            InterpretedIntentSummary = interpretedIntentSummary,
            Confidence = confidence,
            IsLowConfidence = IsLowConfidence(normalizedTranscript, confidence, likelyMentionedApps, taskMemory),
            LooksActionable = looksActionable,
            ReusesTaskContext = reusesTaskContext,
            IsLikelyAmbientAudio = isLikelyAmbientAudio,
            Alternatives = alternatives,
            LikelyMentionedApps = likelyMentionedApps
        };
    }

    private static string NormalizeTranscript(string transcriptText, LongTermMemory longTermMemory)
    {
        string normalizedTranscript = Regex.Replace(transcriptText, @"\s+", " ").Trim().ToLowerInvariant();
        // Whisper ends sentences with punctuation, which stopped "pause." matching "pause".
        normalizedTranscript = normalizedTranscript.TrimEnd('.', '!', ',', ' ');
        normalizedTranscript = normalizedTranscript.Replace("note pad", "notepad", StringComparison.Ordinal);
        normalizedTranscript = normalizedTranscript.Replace("u tube", "youtube", StringComparison.Ordinal);

        foreach ((string alias, string mappedAppName) in longTermMemory.AppAliases)
        {
            if (normalizedTranscript.Contains(alias, StringComparison.OrdinalIgnoreCase))
            {
                normalizedTranscript = normalizedTranscript.Replace(alias, mappedAppName, StringComparison.OrdinalIgnoreCase);
            }
        }

        return normalizedTranscript;
    }

    private static List<string> ExtractLikelyMentionedApps(string normalizedTranscript, LongTermMemory longTermMemory)
    {
        HashSet<string> apps = new(StringComparer.OrdinalIgnoreCase);

        foreach (string knownApp in KnownApps)
        {
            if (normalizedTranscript.Contains(knownApp, StringComparison.OrdinalIgnoreCase))
            {
                apps.Add(knownApp);
            }
        }

        foreach ((string alias, string mappedAppName) in longTermMemory.AppAliases)
        {
            if (normalizedTranscript.Contains(alias, StringComparison.OrdinalIgnoreCase))
            {
                apps.Add(mappedAppName);
            }
        }

        return apps.ToList();
    }

    private static double EstimateConfidence(string normalizedTranscript)
    {
        if (string.IsNullOrWhiteSpace(normalizedTranscript))
        {
            return 0.1;
        }

        if (normalizedTranscript.Length < 4)
        {
            return 0.35;
        }

        if (normalizedTranscript.Any(character => char.IsDigit(character)) && normalizedTranscript.Length < 8)
        {
            return 0.45;
        }

        return 0.7;
    }

    private static double ApplyIntentAwareConfidenceAdjustment(
        double confidence,
        string normalizedTranscript,
        TaskMemory taskMemory,
        IReadOnlyList<string> likelyMentionedApps)
    {
        double adjustedConfidence = confidence;

        if (LooksLikeExplicitDesktopCommand(normalizedTranscript))
        {
            adjustedConfidence = Math.Max(adjustedConfidence, 0.66);
        }

        if (likelyMentionedApps.Count > 0)
        {
            adjustedConfidence = Math.Max(adjustedConfidence, 0.68);
        }

        if (!string.IsNullOrWhiteSpace(taskMemory.ActiveAppName)
            && RefersToExistingContext(normalizedTranscript))
        {
            adjustedConfidence = Math.Max(adjustedConfidence, 0.67);
        }

        return Math.Min(0.95, adjustedConfidence);
    }

    private static bool IsLowConfidence(
        string normalizedTranscript,
        double confidence,
        IReadOnlyList<string> likelyMentionedApps,
        TaskMemory taskMemory)
    {
        if (string.IsNullOrWhiteSpace(normalizedTranscript))
        {
            return true;
        }

        if (LooksLikeExplicitDesktopCommand(normalizedTranscript))
        {
            return confidence < 0.42;
        }

        if (likelyMentionedApps.Count > 0)
        {
            return confidence < 0.46;
        }

        if (!string.IsNullOrWhiteSpace(taskMemory.ActiveAppName)
            && RefersToExistingContext(normalizedTranscript))
        {
            return confidence < 0.48;
        }

        return confidence < 0.55;
    }

    private static bool LooksLikeExplicitDesktopCommand(string normalizedTranscript)
    {
        string[] explicitDesktopCommandHints =
        [
            "open", "launch", "start", "bring", "focus", "move", "minimize", "maximize",
            "close", "type", "write", "play", "pause", "go to", "search", "mute", "unmute", "volume",
            "scroll", "click", "select", "switch", "reply", "draft", "email", "calendar", "event",
            "note", "notes", "summarize", "explain", "code", "debug", "help me", "show me"
        ];

        return explicitDesktopCommandHints.Any(normalizedTranscript.Contains);
    }

    private static bool LooksActionable(
        string normalizedTranscript,
        IReadOnlyList<string> likelyMentionedApps,
        bool reusesTaskContext)
    {
        if (string.IsNullOrWhiteSpace(normalizedTranscript))
        {
            return false;
        }

        if (LooksLikeExplicitDesktopCommand(normalizedTranscript) || likelyMentionedApps.Count > 0 || reusesTaskContext)
        {
            return true;
        }

        return normalizedTranscript.StartsWith("can you ", StringComparison.Ordinal)
            || normalizedTranscript.StartsWith("could you ", StringComparison.Ordinal)
            || normalizedTranscript.StartsWith("please ", StringComparison.Ordinal);
    }

    private static bool IsLikelyAmbientAudio(string normalizedTranscript, bool looksActionable)
    {
        if (looksActionable || string.IsNullOrWhiteSpace(normalizedTranscript))
        {
            return false;
        }

        string[] conversationalPrefixes =
        [
            "can you", "could you", "please", "clicky", "what", "how", "why", "where", "when"
        ];

        if (conversationalPrefixes.Any(prefix => normalizedTranscript.StartsWith(prefix, StringComparison.Ordinal)))
        {
            return false;
        }

        int wordCount = normalizedTranscript.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return wordCount >= 5;
    }

    private static bool RefersToExistingContext(string normalizedTranscript)
    {
        string[] contextualReferences = ["it", "that", "there", "the other screen", "other monitor", "foreground"];
        return contextualReferences.Any(normalizedTranscript.Contains);
    }

    private static List<string> BuildAlternatives(string normalizedTranscript, LongTermMemory longTermMemory)
    {
        List<string> alternatives = [];

        if (normalizedTranscript.Contains("music", StringComparison.OrdinalIgnoreCase)
            && !normalizedTranscript.Contains("apple music", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(longTermMemory.PreferredMusicApp))
        {
            alternatives.Add(normalizedTranscript.Replace("music", longTermMemory.PreferredMusicApp, StringComparison.OrdinalIgnoreCase));
        }

        if (normalizedTranscript.Contains("browser", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(longTermMemory.PreferredBrowser))
        {
            alternatives.Add(normalizedTranscript.Replace("browser", longTermMemory.PreferredBrowser, StringComparison.OrdinalIgnoreCase));
        }

        return alternatives.Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
    }

    private static string BuildIntentSummary(
        string normalizedTranscript,
        TaskMemory taskMemory,
        IReadOnlyList<string> likelyMentionedApps)
    {
        string targetContext = !string.IsNullOrWhiteSpace(taskMemory.ActiveAppName)
            ? $"current app: {taskMemory.ActiveAppName}"
            : "no active task target";

        string appSummary = likelyMentionedApps.Count > 0
            ? $"mentioned apps: {string.Join(", ", likelyMentionedApps)}"
            : "no explicit app mention";

        return $"{appSummary}; {targetContext}; command: {normalizedTranscript}";
    }
}
