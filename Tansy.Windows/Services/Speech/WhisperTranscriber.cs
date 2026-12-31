using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Speech;

// Turns recordings into text with whisper.cpp. Loading the model took longer than using it, so
// whisper-server keeps it loaded. Without whisper-server, whisper-cli does the same more slowly.
public sealed class WhisperTranscriber : IDisposable
{
    // Whisper looks at 30 seconds of sound by default, which is 1500 steps. Looking only at the
    // part with speech is several times quicker. Below 512 it broke down on short words.
    private const int StepsPerSecond = 50;
    private const int MinimumSteps = 512;
    private const int MaximumSteps = 1500;

    // Whisper describes sounds, for example "[typing sounds]", "(coughing)" or just "Ticking sounds".
    private static readonly Regex SoundDescriptionPattern = new(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*|♪|^\s*\w+ing (sounds?|noises?)[.\s]*$", RegexOptions.Compiled);

    private readonly string executablePath;
    private readonly string modelPath;
    private readonly string language;
    private readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly SemaphoreSlim startLock = new(1, 1);
    private Process? serverProcess;
    private Uri? serverAddress;
    private bool isDisposed;

    public WhisperTranscriber(string initializedExecutablePath, string initializedModelPath, string initializedLanguage)
    {
        executablePath = initializedExecutablePath;
        modelPath = initializedModelPath;
        language = initializedLanguage;
    }

    public bool IsAvailable => File.Exists(executablePath) && File.Exists(modelPath);

    private string ServerPath => Path.Combine(Path.GetDirectoryName(executablePath) ?? "", "whisper-server.exe");
    private static int ThreadCount => Math.Clamp(Environment.ProcessorCount / 2, 4, 8);

    public void Prepare()
    {
        if (!IsAvailable || !File.Exists(ServerPath))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await GetServerAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                // Only a speed-up. The real request reports any problem.
                TansyWindowsLogger.LogException("WhisperTranscriber.Prepare", exception);
            }
        });
    }

    // The prompt gives Whisper the spelling of a name. In noise it may repeat the prompt back.
    public async Task<string> TranscribeAsync(byte[] waveFile, string prompt, CancellationToken cancellationToken)
    {
        double seconds = waveFile.Length / (double)(16_000 * sizeof(short));
        int steps = (int)Math.Clamp((seconds + 1.5) * StepsPerSecond, MinimumSteps, MaximumSteps);
        string text = File.Exists(ServerPath)
            ? await TranscribeWithServerAsync(waveFile, prompt, steps, cancellationToken)
            : await TranscribeWithProgramAsync(waveFile, prompt, steps, cancellationToken);
        text = SoundDescriptionPattern.Replace(text, " ").ReplaceLineEndings(" ").Trim();
        return text.Any(char.IsLetterOrDigit) ? Regex.Replace(text, @"\s+", " ") : "";
    }

    private async Task<string> TranscribeWithServerAsync(byte[] waveFile, string prompt, int steps, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt += 1)
        {
            Uri address = await GetServerAsync(cancellationToken);
            using MultipartFormDataContent form = new()
            {
                { new ByteArrayContent(waveFile), "file", "speech.wav" },
                { new StringContent("text"), "response_format" },
                { new StringContent(steps.ToString(CultureInfo.InvariantCulture)), "audio_ctx" },
                { new StringContent(prompt), "prompt" }
            };
            try
            {
                using HttpResponseMessage response = await httpClient.PostAsync(new Uri(address, "inference"), form, cancellationToken);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (HttpRequestException exception) when (attempt == 0)
            {
                TansyWindowsLogger.LogException("WhisperTranscriber: starting whisper-server again", exception);
                StopServer();
            }
        }
    }

    private async Task<Uri> GetServerAsync(CancellationToken cancellationToken)
    {
        await startLock.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            if (serverAddress is not null && serverProcess is { HasExited: false })
            {
                return serverAddress;
            }

            StopServer();
            int port = FindFreePort();
            // It only listens on this computer.
            serverProcess = StartProgram(ServerPath, ["--host", "127.0.0.1", "--port", $"{port}", .. CreateSharedArguments()]);
            ChildProcessGroup.Add(serverProcess);
            // Unread output would eventually block it.
            serverProcess.OutputDataReceived += (_, _) => { };
            serverProcess.ErrorDataReceived += (_, _) => { };
            serverProcess.BeginOutputReadLine();
            serverProcess.BeginErrorReadLine();

            Uri address = new($"http://127.0.0.1:{port}/");
            for (int attempt = 0; attempt < 150; attempt += 1)
            {
                if (serverProcess.HasExited)
                {
                    throw new InvalidOperationException($"whisper-server stopped with exit code {serverProcess.ExitCode}.");
                }

                if (await IsListeningAsync(port, cancellationToken))
                {
                    serverAddress = address;
                    return address;
                }

                await Task.Delay(100, cancellationToken);
            }

            throw new TimeoutException("whisper-server did not start in time.");
        }
        finally
        {
            startLock.Release();
        }
    }

    private static async Task<bool> IsListeningAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using TcpClient client = new();
            await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int FindFreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<string> TranscribeWithProgramAsync(byte[] waveFile, string prompt, int steps, CancellationToken cancellationToken)
    {
        string recordingPath = Path.Combine(Path.GetTempPath(), $"tansy-whisper-{Guid.NewGuid():N}.wav");
        Process? program = null;
        try
        {
            await File.WriteAllBytesAsync(recordingPath, waveFile, cancellationToken);
            program = StartProgram(
                executablePath,
                ["-f", recordingPath, "-np", "-ac", $"{steps}", "--prompt", prompt, .. CreateSharedArguments()]);
            Task<string> errorTask = program.StandardError.ReadToEndAsync(cancellationToken);
            string text = await program.StandardOutput.ReadToEndAsync(cancellationToken);
            await program.WaitForExitAsync(cancellationToken);
            return program.ExitCode == 0
                ? text
                : throw new InvalidOperationException($"whisper-cli failed with exit code {program.ExitCode}. {await errorTask}");
        }
        finally
        {
            KillAndDispose(program);
            File.Delete(recordingPath);
        }
    }

    // One guess without retries (-bs, -bo, -nf). Retrying took up to four times as long.
    private string[] CreateSharedArguments() =>
        ["-m", modelPath, "-l", language, "-nt", "-sns", "-bs", "1", "-bo", "1", "-nf", "-t", $"{ThreadCount}"];

    private static Process StartProgram(string programPath, IEnumerable<string> arguments)
    {
        ProcessStartInfo startInfo = new(programPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {programPath}.");
    }

    private void StopServer()
    {
        serverAddress = null;
        KillAndDispose(serverProcess);
        serverProcess = null;
    }

    private static void KillAndDispose(Process? process)
    {
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill();
                process.WaitForExit(500);
            }
        }
        catch (InvalidOperationException)
        {
            // It ended between the check and the kill.
        }

        process?.Dispose();
    }

    public void Dispose()
    {
        isDisposed = true;
        StopServer();
        httpClient.Dispose();
    }
}
