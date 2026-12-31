using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;

namespace Clicky.Windows.Services.Chat.Subscription;

// Runs requests through the installed `claude` CLI using the user's own Claude login.
// Starting the CLI takes a few seconds, so one process is started ahead of time and
// left waiting on standard input for the next planning request.
public sealed class ClaudeCodeCliRunner : ISubscriptionCliRunner
{
    private const string InstallationHelpText =
        "Claude Code is not installed. Install it from claude.com/claude-code, run 'claude' once to sign in, then restart Clicky.";

    private static readonly TimeSpan MaximumPreparedProcessAge = TimeSpan.FromMinutes(30);

    private readonly SubscriptionOptions subscriptionOptions;
    private readonly object preparedProcessLock = new();
    private PreparedProcess? preparedProcess;
    private bool isDisposed;

    public ClaudeCodeCliRunner(SubscriptionOptions initializedSubscriptionOptions)
    {
        subscriptionOptions = initializedSubscriptionOptions;
    }

    public void PrepareForNextRequest(string systemPrompt)
    {
        _ = Task.Run(() =>
        {
            try
            {
                lock (preparedProcessLock)
                {
                    if (isDisposed || preparedProcess is not null)
                    {
                        return;
                    }

                    preparedProcess = new PreparedProcess(StartClaudeProcess(systemPrompt), systemPrompt, DateTime.UtcNow);
                }
            }
            catch (Exception exception)
            {
                // Preparing is only a speed-up. The real request reports any problem to the user.
                ClickyWindowsLogger.LogException("ClaudeCodeCliRunner.PrepareForNextRequest", exception);
            }
        });
    }

    public async Task<string> RunAsync(
        SubscriptionPrompt subscriptionPrompt,
        Action<string> onAccumulatedTextUpdated,
        CancellationToken cancellationToken)
    {
        Process? waitingProcess = TakePreparedProcess(subscriptionPrompt.SystemPrompt);
        if (waitingProcess is not null)
        {
            try
            {
                return await RunWithProcessAsync(waitingProcess, subscriptionPrompt, onAccumulatedTextUpdated, cancellationToken);
            }
            catch (ClaudeProcessEndedEarlyException exception)
            {
                ClickyWindowsLogger.LogException("ClaudeCodeCliRunner: prepared process was unusable, retrying with a new one", exception);
            }
        }

        return await RunWithProcessAsync(
            StartClaudeProcess(subscriptionPrompt.SystemPrompt),
            subscriptionPrompt,
            onAccumulatedTextUpdated,
            cancellationToken);
    }

    public void Dispose()
    {
        lock (preparedProcessLock)
        {
            isDisposed = true;
            if (preparedProcess is not null)
            {
                SubscriptionCliProcess.KillAndDispose(preparedProcess.Process);
                preparedProcess = null;
            }
        }
    }

    private Process? TakePreparedProcess(string systemPrompt)
    {
        lock (preparedProcessLock)
        {
            if (preparedProcess is null || preparedProcess.SystemPrompt != systemPrompt)
            {
                return null;
            }

            PreparedProcess takenProcess = preparedProcess;
            preparedProcess = null;

            if (takenProcess.Process.HasExited || DateTime.UtcNow - takenProcess.StartedAt > MaximumPreparedProcessAge)
            {
                SubscriptionCliProcess.KillAndDispose(takenProcess.Process);
                return null;
            }

            return takenProcess.Process;
        }
    }

    private Process StartClaudeProcess(string systemPrompt)
    {
        string modelName = string.IsNullOrWhiteSpace(subscriptionOptions.ClaudeModel)
            ? SubscriptionOptions.DefaultClaudeModel
            : subscriptionOptions.ClaudeModel.Trim();

        return SubscriptionCliProcess.Start(
            SubscriptionCliProcess.FindExecutable("claude", InstallationHelpText),
            [
                "-p",
                // No tools, plugins, hooks, or MCP servers: Claude only returns text here, so
                // instructions hidden in something on screen cannot make it run anything itself.
                "--safe-mode",
                "--strict-mcp-config",
                "--tools", "",
                "--model", SubscriptionCliProcess.ValidateModelName(modelName),
                "--effort", "low",
                "--no-session-persistence",
                "--system-prompt-file", WriteSystemPromptFile(systemPrompt),
                "--input-format", "stream-json",
                "--output-format", "stream-json",
                "--include-partial-messages",
                "--verbose"
            ]);
    }

    // The planner prompt is long enough to approach the Windows command-line limit.
    private static string WriteSystemPromptFile(string systemPrompt)
    {
        byte[] systemPromptBytes = Encoding.UTF8.GetBytes(systemPrompt);
        string contentHash = Convert.ToHexString(SHA256.HashData(systemPromptBytes))[..16];
        string systemPromptFilePath = Path.Combine(SubscriptionCliProcess.WorkspaceDirectoryPath, $"system-prompt-{contentHash}.txt");
        if (!File.Exists(systemPromptFilePath) || new FileInfo(systemPromptFilePath).Length != systemPromptBytes.Length)
        {
            File.WriteAllBytes(systemPromptFilePath, systemPromptBytes);
        }

        return systemPromptFilePath;
    }

    private static async Task<string> RunWithProcessAsync(
        Process claudeProcess,
        SubscriptionPrompt subscriptionPrompt,
        Action<string> onAccumulatedTextUpdated,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeoutCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellationTokenSource.CancelAfter(SubscriptionCliProcess.RequestTimeout);
        CancellationToken requestCancellationToken = timeoutCancellationTokenSource.Token;

        try
        {
            Task<string> standardErrorTask = claudeProcess.StandardError.ReadToEndAsync(requestCancellationToken);

            try
            {
                await claudeProcess.StandardInput.WriteLineAsync(BuildUserMessageJson(subscriptionPrompt).AsMemory(), requestCancellationToken);
                claudeProcess.StandardInput.Close();
            }
            catch (IOException exception)
            {
                throw new ClaudeProcessEndedEarlyException("Claude Code closed before it received the request.", exception);
            }

            StringBuilder accumulatedText = new();
            while (await claudeProcess.StandardOutput.ReadLineAsync(requestCancellationToken) is { } outputLine)
            {
                if (!outputLine.StartsWith('{'))
                {
                    continue;
                }

                using JsonDocument outputEvent = JsonDocument.Parse(outputLine);
                JsonElement outputEventRoot = outputEvent.RootElement;
                string? eventType = outputEventRoot.TryGetProperty("type", out JsonElement typeElement) ? typeElement.GetString() : null;

                if (eventType == "stream_event" && TryGetTextDelta(outputEventRoot, out string textDelta))
                {
                    accumulatedText.Append(textDelta);
                    onAccumulatedTextUpdated(accumulatedText.ToString());
                }
                else if (eventType == "result")
                {
                    string resultText = outputEventRoot.TryGetProperty("result", out JsonElement resultElement)
                        ? resultElement.GetString() ?? ""
                        : "";

                    if (outputEventRoot.TryGetProperty("is_error", out JsonElement isErrorElement) && isErrorElement.GetBoolean())
                    {
                        throw new InvalidOperationException($"Claude could not answer: {resultText}");
                    }

                    return resultText;
                }
            }

            string standardErrorText = (await standardErrorTask).Trim();
            throw new ClaudeProcessEndedEarlyException($"Claude Code stopped without answering. {standardErrorText}", null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Claude took too long to answer.");
        }
        finally
        {
            SubscriptionCliProcess.KillAndDispose(claudeProcess);
        }
    }

    private static string BuildUserMessageJson(SubscriptionPrompt subscriptionPrompt)
    {
        List<object> contentBlocks = [];
        foreach (CompanionScreenCapture screenCapture in subscriptionPrompt.ScreenCaptures)
        {
            contentBlocks.Add(new
            {
                type = "image",
                source = new
                {
                    type = "base64",
                    media_type = "image/jpeg",
                    data = Convert.ToBase64String(screenCapture.ImageData)
                }
            });
            contentBlocks.Add(new { type = "text", text = screenCapture.Label });
        }

        contentBlocks.Add(new { type = "text", text = subscriptionPrompt.UserText });

        return JsonSerializer.Serialize(new
        {
            type = "user",
            message = new { role = "user", content = contentBlocks }
        });
    }

    private static bool TryGetTextDelta(JsonElement outputEventRoot, out string textDelta)
    {
        textDelta = "";
        if (!outputEventRoot.TryGetProperty("event", out JsonElement streamEventElement)
            || !streamEventElement.TryGetProperty("delta", out JsonElement deltaElement)
            || !deltaElement.TryGetProperty("type", out JsonElement deltaTypeElement)
            || deltaTypeElement.GetString() != "text_delta"
            || !deltaElement.TryGetProperty("text", out JsonElement textElement))
        {
            return false;
        }

        textDelta = textElement.GetString() ?? "";
        return textDelta.Length > 0;
    }

    private sealed record PreparedProcess(Process Process, string SystemPrompt, DateTime StartedAt);

    private sealed class ClaudeProcessEndedEarlyException(string message, Exception? innerException)
        : Exception(message, innerException);
}
