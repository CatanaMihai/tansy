using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tansy.Windows.Configuration;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Chat.Subscription;

// Runs requests through the installed `codex` CLI using the user's own ChatGPT login.
public sealed class CodexCliRunner : ISubscriptionCliRunner
{
    private const string InstallationHelpText =
        "Codex is not installed. Run 'npm install -g @openai/codex', then 'codex login' to sign in with ChatGPT, then restart Tansy.";

    // Codex keeps a little memory for every request.
    private const int MaximumThreadsPerServer = 200;
    private static readonly TimeSpan MaximumPreparedThreadAge = TimeSpan.FromMinutes(30);

    // A second line of defence. Anything else would be a tool that should have been off.
    private static readonly string[] ExpectedItemTypes = ["userMessage", "agentMessage", "reasoning"];

    // Web search marks its sources with these invisible characters.
    private static readonly Regex SourceMarkerPattern = new("\uE200.*?\uE201|[\uE000-\uF8FF]", RegexOptions.Compiled | RegexOptions.Singleline);

    private readonly SubscriptionOptions subscriptionOptions;
    private readonly SemaphoreSlim serverLock = new(1, 1);
    private CodexAppServer? server;
    private PreparedThread? preparedThread;
    private bool isDisposed;

    private sealed record PreparedThread(CodexAppServer Server, string Id, string SystemPrompt, DateTime StartedAt);

    public CodexCliRunner(SubscriptionOptions initializedSubscriptionOptions)
    {
        subscriptionOptions = initializedSubscriptionOptions;
    }

    public void PrepareForNextRequest(string systemPrompt)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                CodexAppServer runningServer = await GetServerAsync(CancellationToken.None);
                if (preparedThread is null)
                {
                    string threadId = await StartThreadAsync(runningServer, systemPrompt, canSearchWeb: false, CancellationToken.None);
                    preparedThread = new PreparedThread(runningServer, threadId, systemPrompt, DateTime.UtcNow);
                }
            }
            catch (Exception exception) when (!isDisposed)
            {
                // Preparing is only a speed-up. The real request reports any problem to the user.
                TansyWindowsLogger.LogException("CodexCliRunner.PrepareForNextRequest", exception);
            }
            catch (Exception)
            {
                // Tansy is closing.
            }
        });
    }

    public async Task<string> RunAsync(
        SubscriptionPrompt subscriptionPrompt,
        Action<string> onAccumulatedTextUpdated,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SubscriptionCliProcess.RequestTimeout);
        try
        {
            CodexAppServer runningServer = await GetServerAsync(timeout.Token);
            string threadId = TakePreparedThread(runningServer, subscriptionPrompt)
                ?? await StartThreadAsync(runningServer, subscriptionPrompt.SystemPrompt, subscriptionPrompt.CanSearchWeb, timeout.Token);
            return await RunTurnAsync(runningServer, threadId, subscriptionPrompt, subscriptionPrompt.NeedsCarefulThought ? subscriptionOptions.CarefulEffort : subscriptionOptions.UsualEffort, onAccumulatedTextUpdated, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Codex took too long to answer.");
        }
    }

    private async Task<CodexAppServer> GetServerAsync(CancellationToken cancellationToken)
    {
        await serverLock.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            if (server is { IsRunning: true, StartedThreadCount: < MaximumThreadsPerServer })
            {
                return server;
            }

            server?.Dispose();
            server = null;
            server = await CodexAppServer.StartAsync(SubscriptionCliProcess.FindExecutable("codex", InstallationHelpText), cancellationToken);
            return server;
        }
        finally
        {
            serverLock.Release();
        }
    }

    private Task<string> StartThreadAsync(CodexAppServer runningServer, string systemPrompt, bool canSearchWeb, CancellationToken cancellationToken) =>
        runningServer.StartThreadAsync(
            systemPrompt,
            // Without a choice in Tansy's settings, Codex uses the model the user set there.
            string.IsNullOrWhiteSpace(subscriptionOptions.CodexModel)
                ? null
                : SubscriptionCliProcess.ValidateModelName(subscriptionOptions.CodexModel.Trim()),
            canSearchWeb,
            cancellationToken);

    private string? TakePreparedThread(CodexAppServer runningServer, SubscriptionPrompt subscriptionPrompt)
    {
        if (subscriptionPrompt.CanSearchWeb)
        {
            return null;
        }

        PreparedThread? thread = Interlocked.Exchange(ref preparedThread, null);
        return thread is not null
            && ReferenceEquals(thread.Server, runningServer)
            && thread.SystemPrompt == subscriptionPrompt.SystemPrompt
            && DateTime.UtcNow - thread.StartedAt < MaximumPreparedThreadAge
                ? thread.Id
                : null;
    }

    private static async Task<string> RunTurnAsync(
        CodexAppServer runningServer,
        string threadId,
        SubscriptionPrompt subscriptionPrompt,
        string effort,
        Action<string> onAccumulatedTextUpdated,
        CancellationToken cancellationToken)
    {
        string turnId = "";
        bool hasFinished = false;
        try
        {
            JsonElement result = await runningServer.CallAsync(
                "turn/start",
                new JsonObject { ["threadId"] = threadId, ["effort"] = effort, ["input"] = BuildInput(subscriptionPrompt) },
                cancellationToken);
            turnId = result.GetProperty("turn").GetProperty("id").GetString() ?? "";

            StringBuilder message = new();
            string messageId = "";
            await foreach (CodexAppServer.ThreadEvent threadEvent in runningServer.ReadEvents(threadId).ReadAllAsync(cancellationToken))
            {
                switch (threadEvent.Method)
                {
                    case "item/started":
                        RequireExpectedItem(threadEvent.Parameters, subscriptionPrompt.CanSearchWeb);
                        break;
                    case "mcpServer/startupStatus/updated":
                        throw new InvalidOperationException("Codex started an add-on that should be off, so Tansy did not continue.");
                    case "item/agentMessage/delta":
                        string itemId = threadEvent.Parameters.GetProperty("itemId").GetString() ?? "";
                        if (itemId != messageId)
                        {
                            // The last message is the answer. Earlier ones are remarks on the way.
                            messageId = itemId;
                            message.Clear();
                        }

                        message.Append(threadEvent.Parameters.GetProperty("delta").GetString());
                        onAccumulatedTextUpdated(message.ToString());
                        break;
                    case "turn/completed":
                        hasFinished = true;
                        JsonElement turn = threadEvent.Parameters.GetProperty("turn");
                        if (turn.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
                        {
                            throw new InvalidOperationException($"Codex could not answer: {CodexAppServer.ReadMessage(error)}");
                        }

                        return message.Length > 0
                            ? SourceMarkerPattern.Replace(message.ToString(), "")
                            : throw new InvalidOperationException("Codex stopped without answering.");
                }
            }

            throw new InvalidOperationException("Codex stopped without answering.");
        }
        finally
        {
            _ = EndTurnAsync(runningServer, threadId, hasFinished ? "" : turnId);
        }
    }

    private static void RequireExpectedItem(JsonElement parameters, bool canSearchWeb)
    {
        string itemType = parameters.GetProperty("item").GetProperty("type").GetString() ?? "";
        if (!ExpectedItemTypes.Contains(itemType) && !(canSearchWeb && itemType == "webSearch"))
        {
            throw new InvalidOperationException($"Codex tried to use '{itemType}', which should be off, so Tansy did not continue.");
        }
    }

    private static async Task EndTurnAsync(CodexAppServer runningServer, string threadId, string unfinishedTurnId)
    {
        try
        {
            if (unfinishedTurnId.Length > 0)
            {
                using CancellationTokenSource timeLimit = new(TimeSpan.FromSeconds(5));
                await runningServer.CallAsync(
                    "turn/interrupt",
                    new JsonObject { ["threadId"] = threadId, ["turnId"] = unfinishedTurnId },
                    timeLimit.Token);
            }

            await runningServer.ForgetThreadAsync(threadId);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.Log($"CodexCliRunner: could not end a request cleanly: {exception.Message}");
        }
    }

    // Each screenshot follows its label.
    private static JsonArray BuildInput(SubscriptionPrompt subscriptionPrompt)
    {
        JsonArray input = [];
        foreach (Models.CompanionScreenCapture screenCapture in subscriptionPrompt.ScreenCaptures)
        {
            input.Add(CreateText($"image: {screenCapture.Label}"));
            input.Add(new JsonObject
            {
                ["type"] = "image",
                ["url"] = $"data:image/jpeg;base64,{Convert.ToBase64String(screenCapture.ImageData)}"
            });
        }

        input.Add(CreateText(subscriptionPrompt.UserText));
        return input;
    }

    private static JsonObject CreateText(string text) => new() { ["type"] = "text", ["text"] = text, ["text_elements"] = new JsonArray() };

    public void Dispose()
    {
        isDisposed = true;
        server?.Dispose();
    }
}
