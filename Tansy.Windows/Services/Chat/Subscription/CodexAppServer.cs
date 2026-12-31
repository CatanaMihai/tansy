using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Chat.Subscription;

// One running `codex app-server`. It stays signed in and connected between requests, while every
// `codex exec` started from nothing, which took about three seconds and far longer on a slow line.
internal sealed class CodexAppServer : IDisposable
{
    // Codex only returns text here. With its tools off, instructions hidden in something
    // on screen cannot make it run commands or read files itself.
    private static readonly string[] DisabledFeatures =
    [
        "shell_tool", "apps", "plugins", "browser_use", "browser_use_external",
        "computer_use", "in_app_browser", "image_generation", "view_image"
    ];

    private readonly Process process;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pendingCalls = new();
    private readonly ConcurrentDictionary<string, Channel<ThreadEvent>> threadEvents = new();
    private readonly ConcurrentQueue<string> recentErrors = new();
    private JsonObject disabledMcpServers = [];
    private long lastCallId;
    private volatile bool hasEnded;

    public sealed record ThreadEvent(string Method, JsonElement Parameters);

    private CodexAppServer(Process startedProcess)
    {
        process = startedProcess;
    }

    public bool IsRunning => !hasEnded && !process.HasExited;
    public int StartedThreadCount { get; private set; }

    public static async Task<CodexAppServer> StartAsync(string executablePath, CancellationToken cancellationToken)
    {
        CodexAppServer server = new(SubscriptionCliProcess.Start(
            executablePath,
            ["app-server", "-c", "web_search=disabled", .. DisabledFeatures.SelectMany(feature => (string[])["-c", $"features.{feature}=false"])]));
        try
        {
            ChildProcessGroup.Add(server.process);
            _ = Task.Run(server.ReadMessagesAsync, CancellationToken.None);
            _ = Task.Run(server.ReadErrorsAsync, CancellationToken.None);
            await server.CallAsync(
                "initialize",
                new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "tansy", ["version"] = "1" } },
                cancellationToken);
            await server.SendAsync(new JsonObject { ["method"] = "initialized" }, cancellationToken);
            await server.FindMcpServersAsync(cancellationToken);
            return server;
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    // The user's own Codex add-ons can run programs, so every one of them is switched off by name.
    private async Task FindMcpServersAsync(CancellationToken cancellationToken)
    {
        JsonElement result = await CallAsync("config/read", [], cancellationToken);
        JsonElement config = result.GetProperty("config");
        if (config.TryGetProperty("mcp_servers", out JsonElement servers) && servers.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty server in servers.EnumerateObject())
            {
                disabledMcpServers[server.Name] = new JsonObject { ["enabled"] = false };
            }
        }
    }

    public async Task<string> StartThreadAsync(string instructions, string? model, bool canSearchWeb, CancellationToken cancellationToken)
    {
        JsonObject parameters = new()
        {
            ["ephemeral"] = true,
            ["sandbox"] = "read-only",
            ["approvalPolicy"] = "never",
            ["cwd"] = SubscriptionCliProcess.WorkspaceDirectoryPath,
            ["baseInstructions"] = instructions,
            ["config"] = new JsonObject
            {
                ["model_reasoning_effort"] = "low",
                ["web_search"] = canSearchWeb ? "live" : "disabled",
                ["mcp_servers"] = disabledMcpServers.DeepClone()
            }
        };
        if (model is not null)
        {
            parameters["model"] = model;
        }

        JsonElement result = await CallAsync("thread/start", parameters, cancellationToken);
        string threadId = result.GetProperty("thread").GetProperty("id").GetString()!;
        StartedThreadCount += 1;
        GetEvents(threadId);
        return threadId;
    }

    public ChannelReader<ThreadEvent> ReadEvents(string threadId) => GetEvents(threadId).Reader;

    private Channel<ThreadEvent> GetEvents(string threadId) =>
        threadEvents.GetOrAdd(threadId, _ => Channel.CreateUnbounded<ThreadEvent>());

    public async Task ForgetThreadAsync(string threadId)
    {
        threadEvents.TryRemove(threadId, out _);
        await SendCallAsync("thread/unsubscribe", new JsonObject { ["threadId"] = threadId }, CancellationToken.None);
    }

    public async Task<JsonElement> CallAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        TaskCompletionSource<JsonElement> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        long callId = await SendCallAsync(method, parameters, cancellationToken, completion);
        try
        {
            return await completion.Task.WaitAsync(SubscriptionCliProcess.RequestTimeout, cancellationToken);
        }
        finally
        {
            pendingCalls.TryRemove(callId, out _);
        }
    }

    private async Task<long> SendCallAsync(
        string method,
        JsonObject parameters,
        CancellationToken cancellationToken,
        TaskCompletionSource<JsonElement>? completion = null)
    {
        long callId = Interlocked.Increment(ref lastCallId);
        if (completion is not null)
        {
            pendingCalls[callId] = completion;
            if (hasEnded)
            {
                completion.TrySetException(CreateEndedException());
            }
        }

        await SendAsync(new JsonObject { ["id"] = callId, ["method"] = method, ["params"] = parameters }, cancellationToken);
        return callId;
    }

    private async Task SendAsync(JsonObject message, CancellationToken cancellationToken)
    {
        await writeLock.WaitAsync(cancellationToken);
        try
        {
            // Not cancellable: half a message would break every later one.
            await process.StandardInput.WriteLineAsync(message.ToJsonString());
            await process.StandardInput.FlushAsync(CancellationToken.None);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task ReadMessagesAsync()
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.StartsWith('{'))
                {
                    using JsonDocument message = JsonDocument.Parse(line);
                    await HandleMessageAsync(message.RootElement.Clone());
                }
            }
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("CodexAppServer.ReadMessagesAsync", exception);
        }

        hasEnded = true;
        foreach (TaskCompletionSource<JsonElement> call in pendingCalls.Values)
        {
            call.TrySetException(CreateEndedException());
        }

        foreach (Channel<ThreadEvent> events in threadEvents.Values)
        {
            events.Writer.TryComplete(CreateEndedException());
        }
    }

    private async Task HandleMessageAsync(JsonElement message)
    {
        bool hasId = message.TryGetProperty("id", out JsonElement id);
        if (message.TryGetProperty("method", out JsonElement method))
        {
            if (hasId)
            {
                // Codex is asking for permission or for a tool. Neither is ever given.
                await SendAsync(
                    new JsonObject
                    {
                        ["id"] = JsonNode.Parse(id.GetRawText()),
                        ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Not available." }
                    },
                    CancellationToken.None);
                return;
            }

            if (message.TryGetProperty("params", out JsonElement parameters)
                && parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("threadId", out JsonElement threadId)
                && threadId.GetString() is { } eventThreadId
                && threadEvents.TryGetValue(eventThreadId, out Channel<ThreadEvent>? events))
            {
                events.Writer.TryWrite(new ThreadEvent(method.GetString()!, parameters));
            }

            return;
        }

        if (hasId && id.TryGetInt64(out long callId) && pendingCalls.TryGetValue(callId, out TaskCompletionSource<JsonElement>? call))
        {
            if (message.TryGetProperty("error", out JsonElement error))
            {
                call.TrySetException(new InvalidOperationException($"Codex could not answer: {ReadMessage(error)}"));
            }
            else
            {
                call.TrySetResult(message.GetProperty("result"));
            }
        }
    }

    public static string ReadMessage(JsonElement error) =>
        error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out JsonElement message) ? message.GetString() ?? "" : "";

    private async Task ReadErrorsAsync()
    {
        while (await process.StandardError.ReadLineAsync() is { } line)
        {
            recentErrors.Enqueue(line);
            if (recentErrors.Count > 5)
            {
                recentErrors.TryDequeue(out _);
            }
        }
    }

    private InvalidOperationException CreateEndedException() =>
        new($"Codex stopped without answering. {string.Join(" ", recentErrors)}".Trim());

    public void Dispose()
    {
        hasEnded = true;
        SubscriptionCliProcess.KillAndDispose(process);
    }
}
