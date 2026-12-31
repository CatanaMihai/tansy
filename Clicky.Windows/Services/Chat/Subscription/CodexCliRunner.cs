using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;

namespace Clicky.Windows.Services.Chat.Subscription;

// Runs requests through the installed `codex` CLI using the user's own ChatGPT login.
public sealed class CodexCliRunner : ISubscriptionCliRunner
{
    private const string InstallationHelpText =
        "Codex is not installed. Run 'npm install -g @openai/codex', then 'codex login' to sign in with ChatGPT, then restart Clicky.";

    // Codex only returns text here. With its tools off, instructions hidden in something
    // on screen cannot make it run commands or read files itself.
    private static readonly string[] DisabledCodexFeatures =
    [
        "shell_tool", "apps", "plugins", "browser_use", "browser_use_external",
        "computer_use", "in_app_browser", "image_generation", "view_image"
    ];

    private readonly SubscriptionOptions subscriptionOptions;

    public CodexCliRunner(SubscriptionOptions initializedSubscriptionOptions)
    {
        subscriptionOptions = initializedSubscriptionOptions;
    }

    // `codex exec` needs its image files up front, so it cannot be started ahead of time.
    public void PrepareForNextRequest(string systemPrompt)
    {
    }

    public void Dispose()
    {
    }

    public async Task<string> RunAsync(
        SubscriptionPrompt subscriptionPrompt,
        Action<string> onAccumulatedTextUpdated,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeoutCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellationTokenSource.CancelAfter(SubscriptionCliProcess.RequestTimeout);
        CancellationToken requestCancellationToken = timeoutCancellationTokenSource.Token;

        List<string> screenshotFilePaths = [];
        Process? codexProcess = null;
        try
        {
            foreach (byte[] imageData in subscriptionPrompt.ScreenCaptures.Select(screenCapture => screenCapture.ImageData))
            {
                string screenshotFilePath = Path.Combine(Path.GetTempPath(), $"clicky-screen-{Guid.NewGuid():N}.jpg");
                screenshotFilePaths.Add(screenshotFilePath);
                await File.WriteAllBytesAsync(screenshotFilePath, imageData, requestCancellationToken);
            }

            codexProcess = SubscriptionCliProcess.Start(
                SubscriptionCliProcess.FindExecutable("codex", InstallationHelpText),
                BuildArguments(screenshotFilePaths));
            Task<string> standardErrorTask = codexProcess.StandardError.ReadToEndAsync(requestCancellationToken);

            await codexProcess.StandardInput.WriteAsync(BuildPromptText(subscriptionPrompt).AsMemory(), requestCancellationToken);
            codexProcess.StandardInput.Close();

            string finalMessage = "";
            while (await codexProcess.StandardOutput.ReadLineAsync(requestCancellationToken) is { } outputLine)
            {
                if (!outputLine.StartsWith('{'))
                {
                    continue;
                }

                using JsonDocument outputEvent = JsonDocument.Parse(outputLine);
                JsonElement outputEventRoot = outputEvent.RootElement;
                string? eventType = outputEventRoot.TryGetProperty("type", out JsonElement typeElement) ? typeElement.GetString() : null;

                if (eventType == "item.completed"
                    && outputEventRoot.TryGetProperty("item", out JsonElement itemElement)
                    && itemElement.TryGetProperty("type", out JsonElement itemTypeElement)
                    && itemTypeElement.GetString() == "agent_message"
                    && itemElement.TryGetProperty("text", out JsonElement textElement))
                {
                    finalMessage = textElement.GetString() ?? "";
                    onAccumulatedTextUpdated(finalMessage);
                }
                else if (eventType == "turn.failed")
                {
                    string errorMessage = outputEventRoot.TryGetProperty("error", out JsonElement errorElement)
                        && errorElement.TryGetProperty("message", out JsonElement messageElement)
                            ? messageElement.GetString() ?? ""
                            : "";
                    throw new InvalidOperationException($"Codex could not answer: {errorMessage}");
                }
                else if (eventType == "turn.completed" && finalMessage.Length > 0)
                {
                    return finalMessage;
                }
            }

            string standardErrorText = (await standardErrorTask).Trim();
            throw new InvalidOperationException($"Codex stopped without answering. {standardErrorText}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Codex took too long to answer.");
        }
        finally
        {
            if (codexProcess is not null)
            {
                SubscriptionCliProcess.KillAndDispose(codexProcess);
            }

            foreach (string screenshotFilePath in screenshotFilePaths)
            {
                TryDeleteFile(screenshotFilePath);
            }
        }
    }

    private List<string> BuildArguments(IReadOnlyList<string> screenshotFilePaths)
    {
        List<string> arguments =
        [
            "exec",
            "--json",
            "--ephemeral",
            "--skip-git-repo-check",
            "--ignore-user-config",
            "--ignore-rules",
            "--sandbox", "read-only",
            "-c", "model_reasoning_effort=low",
            "-c", "web_search=disabled"
        ];

        foreach (string disabledCodexFeature in DisabledCodexFeatures)
        {
            arguments.Add("-c");
            arguments.Add($"features.{disabledCodexFeature}=false");
        }

        if (!string.IsNullOrWhiteSpace(subscriptionOptions.CodexModel))
        {
            arguments.Add("--model");
            arguments.Add(SubscriptionCliProcess.ValidateModelName(subscriptionOptions.CodexModel.Trim()));
        }

        foreach (string screenshotFilePath in screenshotFilePaths)
        {
            arguments.Add($"--image={screenshotFilePath}");
        }

        // Read the prompt from standard input.
        arguments.Add("-");
        return arguments;
    }

    // `codex exec` has no system prompt option and attaches images separately from the text,
    // so the instructions come first and each screenshot is matched to its label by order.
    private static string BuildPromptText(SubscriptionPrompt subscriptionPrompt)
    {
        StringBuilder promptTextBuilder = new();
        promptTextBuilder.AppendLine(subscriptionPrompt.SystemPrompt);
        promptTextBuilder.AppendLine();
        for (int screenIndex = 0; screenIndex < subscriptionPrompt.ScreenCaptures.Count; screenIndex += 1)
        {
            promptTextBuilder.AppendLine($"attached image {screenIndex + 1}: {subscriptionPrompt.ScreenCaptures[screenIndex].Label}");
        }

        promptTextBuilder.AppendLine();
        promptTextBuilder.AppendLine(subscriptionPrompt.UserText);
        return promptTextBuilder.ToString();
    }

    private static void TryDeleteFile(string filePath)
    {
        try
        {
            File.Delete(filePath);
        }
        catch
        {
            // Best effort: the file is in the temp folder.
        }
    }
}
