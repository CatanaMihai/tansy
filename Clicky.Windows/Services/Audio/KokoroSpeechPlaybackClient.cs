using System.Diagnostics;
using System.Globalization;
using System.IO;
using Clicky.Windows.Configuration;

namespace Clicky.Windows.Services.Audio;

// A natural-sounding voice that runs on this computer, through kokoro_speak.py.
public sealed class KokoroSpeechPlaybackClient : VoiceProcessPlaybackClient
{
    private readonly LocalRuntimeOptions localRuntimeOptions;

    public KokoroSpeechPlaybackClient(LocalRuntimeOptions initializedLocalRuntimeOptions) : base(initializedStartsAhead: true)
    {
        localRuntimeOptions = initializedLocalRuntimeOptions;
        PrepareNextProcess();
    }

    protected override string VoiceName => "Kokoro";
    private string PythonPath => Path.Combine(localRuntimeOptions.KokoroFolderPath, "venv", "Scripts", "python.exe");
    private static string ScriptPath => Path.Combine(AppContext.BaseDirectory, "kokoro_speak.py");

    protected override ProcessStartInfo CreateStartInfo()
    {
        ProcessStartInfo startInfo = new(PythonPath);
        startInfo.ArgumentList.Add(ScriptPath);
        startInfo.ArgumentList.Add(localRuntimeOptions.KokoroFolderPath);
        startInfo.ArgumentList.Add(localRuntimeOptions.KokoroVoiceName);
        startInfo.ArgumentList.Add(localRuntimeOptions.VoiceSpeed.ToString("0.###", CultureInfo.InvariantCulture));
        return startInfo;
    }

    protected override int ReadSampleRate() => 24_000;

    protected override void RequireConfiguredFiles()
    {
        string[] requiredFiles =
        [
            PythonPath,
            ScriptPath,
            Path.Combine(localRuntimeOptions.KokoroFolderPath, "kokoro-v1.0.onnx"),
            Path.Combine(localRuntimeOptions.KokoroFolderPath, "voices-v1.0.bin")
        ];
        if (requiredFiles.FirstOrDefault(file => !File.Exists(file)) is string missingFile)
        {
            throw new InvalidOperationException($"Kokoro is missing {missingFile}.");
        }
    }
}
