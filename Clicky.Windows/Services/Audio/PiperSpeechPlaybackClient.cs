using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Clicky.Windows.Configuration;

namespace Clicky.Windows.Services.Audio;

public sealed class PiperSpeechPlaybackClient : VoiceProcessPlaybackClient
{
    private readonly LocalRuntimeOptions localRuntimeOptions;

    public PiperSpeechPlaybackClient(LocalRuntimeOptions initializedLocalRuntimeOptions, bool startsAhead = true) : base(startsAhead)
    {
        localRuntimeOptions = initializedLocalRuntimeOptions;
        PrepareNextProcess();
    }

    protected override string VoiceName => "Piper";

    protected override ProcessStartInfo CreateStartInfo()
    {
        ProcessStartInfo startInfo = new(localRuntimeOptions.PiperExecutablePath);
        startInfo.ArgumentList.Add("--model");
        startInfo.ArgumentList.Add(localRuntimeOptions.PiperModelPath);
        startInfo.ArgumentList.Add("--output-raw");
        // Piper asks how long sounds last, the opposite of how fast they go.
        startInfo.ArgumentList.Add("--length-scale");
        startInfo.ArgumentList.Add((1 / localRuntimeOptions.VoiceSpeed).ToString("0.###", CultureInfo.InvariantCulture));
        if (localRuntimeOptions.PiperSpeakerId is int speakerId)
        {
            startInfo.ArgumentList.Add("--speaker");
            startInfo.ArgumentList.Add(speakerId.ToString(CultureInfo.InvariantCulture));
        }

        return startInfo;
    }

    protected override int ReadSampleRate()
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

    protected override void RequireConfiguredFiles()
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
}
