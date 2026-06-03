using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;

namespace Clicky.Windows.Services.Chat;

public sealed class LocalOllamaChatClient : IChatClient
{
    private readonly HttpClient httpClient;
    private readonly LocalRuntimeOptions localRuntimeOptions;

    public LocalOllamaChatClient(LocalRuntimeOptions initializedLocalRuntimeOptions)
    {
        localRuntimeOptions = initializedLocalRuntimeOptions;
        httpClient = new HttpClient
        {
            BaseAddress = new Uri(localRuntimeOptions.OllamaBaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromMinutes(10)
        };
    }

    public async Task<string> StreamResponseAsync(
        ChatRequest chatRequest,
        Action<ChatStreamUpdate> onStreamUpdate,
        CancellationToken cancellationToken)
    {
        ClickyWindowsLogger.Log(
            $"LocalOllamaChatClient: sending request to {httpClient.BaseAddress} with model '{localRuntimeOptions.OllamaModel}' and {chatRequest.ScreenCaptures.Count} screen(s).");
        using HttpRequestMessage requestMessage = new(HttpMethod.Post, "api/chat");
        requestMessage.Content = JsonContent.Create(new
        {
            model = localRuntimeOptions.OllamaModel,
            stream = true,
            messages = BuildMessages(chatRequest)
        });

        using HttpResponseMessage responseMessage = await httpClient.SendAsync(
            requestMessage,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        responseMessage.EnsureSuccessStatusCode();

        using Stream responseStream = await responseMessage.Content.ReadAsStreamAsync(cancellationToken);
        using StreamReader responseStreamReader = new(responseStream);

        StringBuilder accumulatedResponseText = new();
        while (!responseStreamReader.EndOfStream && !cancellationToken.IsCancellationRequested)
        {
            string? line = await responseStreamReader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using JsonDocument payloadJsonDocument = JsonDocument.Parse(line);
            JsonElement rootElement = payloadJsonDocument.RootElement;

            if (rootElement.TryGetProperty("message", out JsonElement messageElement)
                && messageElement.TryGetProperty("content", out JsonElement contentElement))
            {
                string contentChunk = contentElement.GetString() ?? "";
                if (!string.IsNullOrEmpty(contentChunk))
                {
                    accumulatedResponseText.Append(contentChunk);
                    onStreamUpdate(new ChatStreamUpdate
                    {
                        FullText = accumulatedResponseText.ToString()
                    });
                }
            }

            if (rootElement.TryGetProperty("done", out JsonElement doneElement)
                && doneElement.ValueKind is JsonValueKind.True)
            {
                break;
            }
        }

        ClickyWindowsLogger.Log($"LocalOllamaChatClient: response completed. text length={accumulatedResponseText.Length}.");
        return accumulatedResponseText.ToString();
    }

    private static object[] BuildMessages(ChatRequest chatRequest)
    {
        List<object> messages = [];

        foreach (ConversationHistoryEntry conversationHistoryEntry in chatRequest.ConversationHistory)
        {
            messages.Add(new { role = "user", content = conversationHistoryEntry.UserPlaceholder });
            messages.Add(new { role = "assistant", content = conversationHistoryEntry.AssistantResponse });
        }

        string imageLabelsText = string.Join(
            Environment.NewLine,
            chatRequest.ScreenCaptures.Select(screenCapture => $"{screenCapture.Label}"));

        string userContent = $"""
        system guidance:
        {chatRequest.SystemPrompt}

        attached screens:
        {imageLabelsText}

        user request:
        {chatRequest.UserPrompt}
        """;

        messages.Add(new
        {
            role = "user",
            content = userContent,
            images = chatRequest.ScreenCaptures.Select(screenCapture => Convert.ToBase64String(screenCapture.ImageData)).ToArray()
        });

        return messages.ToArray();
    }
}
