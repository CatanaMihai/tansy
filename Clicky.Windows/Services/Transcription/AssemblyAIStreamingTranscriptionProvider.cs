using System.Net.Http;
using System.Net.WebSockets;
using System.IO;
using System.Text;
using System.Text.Json;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using NAudio.Wave;

namespace Clicky.Windows.Services.Transcription;

public sealed class AssemblyAIStreamingTranscriptionProvider : ITranscriptionProvider
{
    private const int TargetSampleRate = 16_000;
    private const int ChannelCount = 1;
    private const int BitsPerSample = 16;
    private static readonly TimeSpan TemporaryTokenLifetime = TimeSpan.FromSeconds(480);
    private static readonly TimeSpan TemporaryTokenRefreshMargin = TimeSpan.FromSeconds(75);
    private static readonly TimeSpan BeginMessageTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan FinalTranscriptWaitTimeout = TimeSpan.FromSeconds(3);

    private readonly HttpClient httpClient;
    private readonly WorkerProxyOptions workerProxyOptions;
    private readonly object sessionStateLock = new();
    private readonly object tokenCacheLock = new();

    private ClientWebSocket? currentWebSocket;
    private WaveInEvent? microphoneCapture;
    private CancellationTokenSource? receiveLoopCancellationTokenSource;
    private Task? receiveLoopTask;
    private readonly StringBuilder latestTranscriptTextBuilder = new();
    private readonly Dictionary<int, StoredTurnTranscript> storedTurnTranscriptsByOrder = [];
    private string activeTurnTranscriptText = "";
    private int? activeTurnOrder;
    private bool hasDeliveredFinalTranscript;
    private long totalAudioBytesSent;
    private string? cachedTemporaryToken;
    private DateTimeOffset cachedTemporaryTokenExpiresAt = DateTimeOffset.MinValue;
    private Task<string>? temporaryTokenFetchTask;
    private TaskCompletionSource readyForAudioTaskCompletionSource = CreateAsyncTaskCompletionSource();
    private TaskCompletionSource<string> finalTranscriptTaskCompletionSource = CreateTranscriptTaskCompletionSource();

    public event EventHandler<string>? PartialTranscriptUpdated;

    public AssemblyAIStreamingTranscriptionProvider(WorkerProxyOptions initializedWorkerProxyOptions)
    {
        workerProxyOptions = initializedWorkerProxyOptions;
        httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(1)
        };
    }

    public async Task StartStreamingSessionAsync(CancellationToken cancellationToken)
    {
        await CancelStreamingSessionAsync(CancellationToken.None);
        ResetSessionState();

        string temporaryToken = await GetReusableTemporaryTokenAsync(cancellationToken);
        Uri webSocketUri = new($"wss://streaming.assemblyai.com/v3/ws?sample_rate={TargetSampleRate}&speech_model=universal-streaming-english&token={temporaryToken}");

        ClientWebSocket connectedWebSocket = new();
        await connectedWebSocket.ConnectAsync(webSocketUri, cancellationToken);

        CancellationTokenSource linkedReceiveLoopCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        currentWebSocket = connectedWebSocket;
        receiveLoopCancellationTokenSource = linkedReceiveLoopCancellationTokenSource;
        receiveLoopTask = Task.Run(
            () => ReceiveLoopAsync(connectedWebSocket, linkedReceiveLoopCancellationTokenSource.Token),
            linkedReceiveLoopCancellationTokenSource.Token);

        Task completedReadyTask = await Task.WhenAny(
            readyForAudioTaskCompletionSource.Task,
            Task.Delay(BeginMessageTimeout, cancellationToken));

        if (completedReadyTask != readyForAudioTaskCompletionSource.Task)
        {
            if (connectedWebSocket.State == WebSocketState.Open)
            {
                ClickyWindowsLogger.Log(
                    "AssemblyAIStreamingTranscriptionProvider: timed out waiting for 'begin', but the websocket is open. Starting microphone capture anyway.");
            }
            else
            {
                throw new TimeoutException("AssemblyAI did not acknowledge the streaming session before audio capture began.");
            }
        }
        StartMicrophoneCapture();
    }

    public async Task<FinalTranscriptResult> StopStreamingSessionAsync(CancellationToken cancellationToken)
    {
        StopMicrophoneCapture();

        ClientWebSocket? webSocket = currentWebSocket;
        if (webSocket is not null && webSocket.State == WebSocketState.Open)
        {
            await SendJsonMessageAsync(webSocket, new { type = "ForceEndpoint" }, cancellationToken);
        }

        string finalTranscriptText = ComposeFullTranscript();
        Task completedFinalTranscriptTask = await Task.WhenAny(
            finalTranscriptTaskCompletionSource.Task,
            Task.Delay(FinalTranscriptWaitTimeout, cancellationToken));

        if (completedFinalTranscriptTask == finalTranscriptTaskCompletionSource.Task)
        {
            finalTranscriptText = await finalTranscriptTaskCompletionSource.Task;
        }

        await CloseAndDisposeSessionAsync(cancellationToken, "completed");

        if (string.IsNullOrWhiteSpace(finalTranscriptText))
        {
            finalTranscriptText = ComposeFullTranscript();
        }

        PrimeNextTemporaryTokenFetch();

        return new FinalTranscriptResult
        {
            Text = finalTranscriptText.Trim(),
            RawText = finalTranscriptText.Trim(),
            Confidence = string.IsNullOrWhiteSpace(finalTranscriptText) ? 0.2 : 0.88,
            Alternatives = []
        };
    }

    public async Task CancelStreamingSessionAsync(CancellationToken cancellationToken)
    {
        StopMicrophoneCapture();
        await CloseAndDisposeSessionAsync(cancellationToken, "cancelled");
        ResetSessionState();
        PrimeNextTemporaryTokenFetch();
    }

    private async Task<string> GetReusableTemporaryTokenAsync(CancellationToken cancellationToken)
    {
        Task<string>? inflightFetchTask;
        lock (tokenCacheLock)
        {
            if (!string.IsNullOrWhiteSpace(cachedTemporaryToken)
                && DateTimeOffset.UtcNow < cachedTemporaryTokenExpiresAt - TemporaryTokenRefreshMargin)
            {
                ClickyWindowsLogger.Log("AssemblyAIStreamingTranscriptionProvider: reusing cached temporary token.");
                return cachedTemporaryToken!;
            }

            temporaryTokenFetchTask ??= FetchAndCacheTemporaryTokenAsync(cancellationToken);
            inflightFetchTask = temporaryTokenFetchTask;
        }

        string token = await inflightFetchTask;
        lock (tokenCacheLock)
        {
            if (ReferenceEquals(temporaryTokenFetchTask, inflightFetchTask))
            {
                temporaryTokenFetchTask = null;
            }
        }

        return token;
    }

    private async Task<string> FetchAndCacheTemporaryTokenAsync(CancellationToken cancellationToken)
    {
        using HttpRequestMessage requestMessage = new(HttpMethod.Post, workerProxyOptions.TranscribeTokenUrl);
        using HttpResponseMessage responseMessage = await httpClient.SendAsync(requestMessage, cancellationToken);
        responseMessage.EnsureSuccessStatusCode();

        using Stream responseStream = await responseMessage.Content.ReadAsStreamAsync(cancellationToken);
        using JsonDocument jsonDocument = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken);

        string token = jsonDocument.RootElement.GetProperty("token").GetString()
            ?? throw new InvalidOperationException("AssemblyAI token response did not include a token.");

        lock (tokenCacheLock)
        {
            cachedTemporaryToken = token;
            cachedTemporaryTokenExpiresAt = DateTimeOffset.UtcNow.Add(TemporaryTokenLifetime);
        }

        ClickyWindowsLogger.Log("AssemblyAIStreamingTranscriptionProvider: fetched and cached a new temporary token.");
        return token;
    }

    private void StartMicrophoneCapture()
    {
        int deviceCount = WaveInEvent.DeviceCount;
        ClickyWindowsLogger.Log($"AssemblyAIStreamingTranscriptionProvider: WaveIn device count = {deviceCount}.");
        for (int deviceIndex = 0; deviceIndex < deviceCount; deviceIndex++)
        {
            WaveInCapabilities capabilities = WaveInEvent.GetCapabilities(deviceIndex);
            ClickyWindowsLogger.Log($"AssemblyAIStreamingTranscriptionProvider: device {deviceIndex} = '{capabilities.ProductName}', channels={capabilities.Channels}.");
        }

        if (deviceCount == 0)
        {
            throw new InvalidOperationException("No microphone input device was found by NAudio. Check Windows sound settings and that a recording device is enabled.");
        }

        totalAudioBytesSent = 0;

        WaveInEvent initializedMicrophoneCapture = new()
        {
            DeviceNumber = 0,
            WaveFormat = new WaveFormat(TargetSampleRate, BitsPerSample, ChannelCount),
            BufferMilliseconds = 100,
            NumberOfBuffers = 3
        };

        initializedMicrophoneCapture.DataAvailable += HandleMicrophoneDataAvailable;
        initializedMicrophoneCapture.RecordingStopped += HandleMicrophoneRecordingStopped;
        initializedMicrophoneCapture.StartRecording();

        microphoneCapture = initializedMicrophoneCapture;
        ClickyWindowsLogger.Log("AssemblyAIStreamingTranscriptionProvider: microphone capture started.");
    }

    private void StopMicrophoneCapture()
    {
        WaveInEvent? activeMicrophoneCapture = microphoneCapture;
        if (activeMicrophoneCapture is null)
        {
            return;
        }

        activeMicrophoneCapture.DataAvailable -= HandleMicrophoneDataAvailable;
        activeMicrophoneCapture.RecordingStopped -= HandleMicrophoneRecordingStopped;

        try
        {
            activeMicrophoneCapture.StopRecording();
        }
        catch
        {
            // The capture device may already be stopping or disposed. This
            // should not block transcript finalization.
        }

        activeMicrophoneCapture.Dispose();
        microphoneCapture = null;
    }

    private async void HandleMicrophoneDataAvailable(object? sender, WaveInEventArgs e)
    {
        try
        {
            ClientWebSocket? webSocket = currentWebSocket;
            if (webSocket is null || webSocket.State != WebSocketState.Open || e.BytesRecorded <= 0)
            {
                return;
            }

            byte[] audioBytes = new byte[e.BytesRecorded];
            Buffer.BlockCopy(e.Buffer, 0, audioBytes, 0, e.BytesRecorded);

            // Compute peak amplitude to detect silence vs. real audio
            short peak = 0;
            for (int i = 0; i + 1 < audioBytes.Length; i += 2)
            {
                short sample = (short)(audioBytes[i] | (audioBytes[i + 1] << 8));
                short magnitude = sample == short.MinValue ? short.MaxValue : Math.Abs(sample);
                if (magnitude > peak)
                {
                    peak = magnitude;
                }
            }

            totalAudioBytesSent += e.BytesRecorded;
            if (totalAudioBytesSent % 32000 < e.BytesRecorded)
            {
                ClickyWindowsLogger.Log($"AssemblyAIStreamingTranscriptionProvider: sent ~{totalAudioBytesSent} bytes, latest peak amplitude={peak}.");
            }

            await webSocket.SendAsync(audioBytes, WebSocketMessageType.Binary, true, CancellationToken.None);
        }
        catch (Exception exception)
        {
            TryResolveFinalTranscript(ComposeFullTranscript());
            finalTranscriptTaskCompletionSource.TrySetException(exception);
        }
    }

    private void HandleMicrophoneRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            finalTranscriptTaskCompletionSource.TrySetException(e.Exception);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket webSocket, CancellationToken cancellationToken)
    {
        byte[] receiveBuffer = new byte[8192];

        try
        {
            while (webSocket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                using MemoryStream messageBuffer = new();

                WebSocketReceiveResult receiveResult;
                do
                {
                    receiveResult = await webSocket.ReceiveAsync(receiveBuffer, cancellationToken);

                    if (receiveResult.MessageType == WebSocketMessageType.Close)
                    {
                        TryResolveFinalTranscript(ComposeFullTranscript());
                        return;
                    }

                    messageBuffer.Write(receiveBuffer, 0, receiveResult.Count);
                }
                while (!receiveResult.EndOfMessage);

                string messageText = Encoding.UTF8.GetString(messageBuffer.ToArray());
                HandleAssemblyAiMessage(messageText);
            }
        }
        catch (OperationCanceledException)
        {
            TryResolveFinalTranscript(ComposeFullTranscript());
        }
        catch (WebSocketException)
        {
            TryResolveFinalTranscript(ComposeFullTranscript());
        }
        catch (Exception exception)
        {
            finalTranscriptTaskCompletionSource.TrySetException(exception);
        }
    }

    private void HandleAssemblyAiMessage(string messageText)
    {
        using JsonDocument payloadJsonDocument = JsonDocument.Parse(messageText);
        JsonElement rootElement = payloadJsonDocument.RootElement;

        if (!rootElement.TryGetProperty("type", out JsonElement typeElement))
        {
            return;
        }

        string? messageType = typeElement.GetString();
        ClickyWindowsLogger.Log($"AssemblyAIStreamingTranscriptionProvider: received websocket message type '{messageType}' — full: {messageText[..Math.Min(messageText.Length, 400)]}");

        if (string.Equals(messageType, "begin", StringComparison.OrdinalIgnoreCase))
        {
            readyForAudioTaskCompletionSource.TrySetResult();
            return;
        }

        if (string.Equals(messageType, "termination", StringComparison.OrdinalIgnoreCase))
        {
            TryResolveFinalTranscript(ComposeFullTranscript());
            return;
        }

        if (!string.Equals(messageType, "turn", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string transcriptText = rootElement.TryGetProperty("transcript", out JsonElement transcriptElement)
            ? transcriptElement.GetString()?.Trim() ?? ""
            : "";

        int turnOrder = rootElement.TryGetProperty("turn_order", out JsonElement turnOrderElement)
            && turnOrderElement.TryGetInt32(out int parsedTurnOrder)
            ? parsedTurnOrder
            : activeTurnOrder ?? (storedTurnTranscriptsByOrder.Count == 0 ? 0 : storedTurnTranscriptsByOrder.Keys.Max() + 1);

        bool isEndOfTurn = rootElement.TryGetProperty("end_of_turn", out JsonElement endOfTurnElement)
            && endOfTurnElement.ValueKind is JsonValueKind.True or JsonValueKind.False
            && endOfTurnElement.GetBoolean();

        bool isFormattedTurn = rootElement.TryGetProperty("turn_is_formatted", out JsonElement formattedElement)
            && formattedElement.ValueKind is JsonValueKind.True or JsonValueKind.False
            && formattedElement.GetBoolean();

        lock (sessionStateLock)
        {
            if (isEndOfTurn || isFormattedTurn)
            {
                activeTurnOrder = null;
                activeTurnTranscriptText = "";

                if (!string.IsNullOrWhiteSpace(transcriptText))
                {
                    storedTurnTranscriptsByOrder[turnOrder] = new StoredTurnTranscript
                    {
                        TranscriptText = transcriptText,
                        IsFormatted = isFormattedTurn
                    };
                }
            }
            else
            {
                activeTurnOrder = turnOrder;
                activeTurnTranscriptText = transcriptText;
            }
        }

        string fullTranscriptText = ComposeFullTranscript();

        if (!string.IsNullOrWhiteSpace(fullTranscriptText))
        {
            PartialTranscriptUpdated?.Invoke(this, fullTranscriptText);
        }

        if (isEndOfTurn || isFormattedTurn)
        {
            TryResolveFinalTranscript(fullTranscriptText);
        }
    }

    private string ComposeFullTranscript()
    {
        lock (sessionStateLock)
        {
            latestTranscriptTextBuilder.Clear();

            IEnumerable<string> committedTranscriptParts = storedTurnTranscriptsByOrder
                .OrderBy(turnEntry => turnEntry.Key)
                .Select(turnEntry => turnEntry.Value.TranscriptText)
                .Where(transcriptText => !string.IsNullOrWhiteSpace(transcriptText));

            foreach (string committedTranscriptPart in committedTranscriptParts)
            {
                if (latestTranscriptTextBuilder.Length > 0)
                {
                    latestTranscriptTextBuilder.Append(' ');
                }

                latestTranscriptTextBuilder.Append(committedTranscriptPart.Trim());
            }

            if (!string.IsNullOrWhiteSpace(activeTurnTranscriptText))
            {
                if (latestTranscriptTextBuilder.Length > 0)
                {
                    latestTranscriptTextBuilder.Append(' ');
                }

                latestTranscriptTextBuilder.Append(activeTurnTranscriptText.Trim());
            }

            return latestTranscriptTextBuilder.ToString().Trim();
        }
    }

    private void TryResolveFinalTranscript(string transcriptText)
    {
        if (hasDeliveredFinalTranscript)
        {
            return;
        }

        hasDeliveredFinalTranscript = true;
        finalTranscriptTaskCompletionSource.TrySetResult(transcriptText.Trim());
    }

    private async Task CloseAndDisposeSessionAsync(CancellationToken cancellationToken, string closeReason)
    {
        receiveLoopCancellationTokenSource?.Cancel();

        ClientWebSocket? webSocket = currentWebSocket;
        currentWebSocket = null;

        if (webSocket is not null)
        {
            try
            {
                if (webSocket.State == WebSocketState.Open || webSocket.State == WebSocketState.CloseReceived)
                {
                    await SendJsonMessageAsync(webSocket, new { type = "Terminate" }, cancellationToken);
                    await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, closeReason, cancellationToken);
                }
            }
            catch
            {
                // Shutdown should be best-effort so a half-closed socket does not
                // stop the rest of the interaction pipeline.
            }
            finally
            {
                webSocket.Dispose();
            }
        }

        if (receiveLoopTask is not null)
        {
            try
            {
                await receiveLoopTask;
            }
            catch
            {
                // The receive loop already surfaced its useful error to the final
                // transcript task if needed. Ignore shutdown exceptions here.
            }
        }

        receiveLoopTask = null;
        receiveLoopCancellationTokenSource?.Dispose();
        receiveLoopCancellationTokenSource = null;
    }

    private void ResetSessionState()
    {
        lock (sessionStateLock)
        {
            storedTurnTranscriptsByOrder.Clear();
            activeTurnTranscriptText = "";
            activeTurnOrder = null;
            latestTranscriptTextBuilder.Clear();
        }

        hasDeliveredFinalTranscript = false;
        readyForAudioTaskCompletionSource = CreateAsyncTaskCompletionSource();
        finalTranscriptTaskCompletionSource = CreateTranscriptTaskCompletionSource();
    }

    private static Task SendJsonMessageAsync(ClientWebSocket webSocket, object payload, CancellationToken cancellationToken)
    {
        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        return webSocket.SendAsync(payloadBytes, WebSocketMessageType.Text, true, cancellationToken);
    }

    private static TaskCompletionSource CreateAsyncTaskCompletionSource()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static TaskCompletionSource<string> CreateTranscriptTaskCompletionSource()
    {
        return new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private void PrimeNextTemporaryTokenFetch()
    {
        lock (tokenCacheLock)
        {
            if (!string.IsNullOrWhiteSpace(cachedTemporaryToken)
                && DateTimeOffset.UtcNow < cachedTemporaryTokenExpiresAt - TemporaryTokenRefreshMargin)
            {
                return;
            }

            if (temporaryTokenFetchTask is not null)
            {
                return;
            }

            temporaryTokenFetchTask = Task.Run(async () =>
            {
                try
                {
                    using CancellationTokenSource warmupCancellationTokenSource = new(TimeSpan.FromSeconds(15));
                    return await FetchAndCacheTemporaryTokenAsync(warmupCancellationTokenSource.Token);
                }
                catch (Exception exception)
                {
                    ClickyWindowsLogger.LogException("AssemblyAIStreamingTranscriptionProvider.PrimeNextTemporaryTokenFetch", exception);
                    throw;
                }
            });
        }
    }

    private sealed class StoredTurnTranscript
    {
        public required string TranscriptText { get; init; }
        public required bool IsFormatted { get; init; }
    }
}
