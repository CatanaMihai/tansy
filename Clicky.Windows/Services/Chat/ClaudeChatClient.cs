using System.Net.Http.Json;
using System.Net.Http;
using System.IO;
using System.Text;
using System.Text.Json;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Models;

namespace Clicky.Windows.Services.Chat;

public sealed class ClaudeChatClient : IChatClient
{
    private readonly HttpClient httpClient;
    private readonly WorkerProxyOptions workerProxyOptions;

    public ClaudeChatClient(WorkerProxyOptions initializedWorkerProxyOptions)
    {
        workerProxyOptions = initializedWorkerProxyOptions;
        httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
    }

    public async Task<string> StreamResponseAsync(
        ChatRequest chatRequest,
        Action<ChatStreamUpdate> onStreamUpdate,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage requestMessage = new(HttpMethod.Post, workerProxyOptions.ChatUrl);
        requestMessage.Headers.Accept.ParseAdd("text/event-stream");

        object requestBody = new
        {
            model = chatRequest.Model,
            max_tokens = 1024,
            stream = true,
            system = chatRequest.SystemPrompt,
            messages = BuildMessages(chatRequest)
        };

        requestMessage.Content = JsonContent.Create(requestBody);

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
            string? responseLine = await responseStreamReader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(responseLine) || !responseLine.StartsWith("data: ", StringComparison.Ordinal))
            {
                continue;
            }

            string payloadText = responseLine[6..];
            if (payloadText == "[DONE]")
            {
                break;
            }

            using JsonDocument payloadJsonDocument = JsonDocument.Parse(payloadText);
            if (!payloadJsonDocument.RootElement.TryGetProperty("type", out JsonElement payloadTypeElement))
            {
                continue;
            }

            if (!string.Equals(payloadTypeElement.GetString(), "content_block_delta", StringComparison.Ordinal))
            {
                continue;
            }

            if (!payloadJsonDocument.RootElement.TryGetProperty("delta", out JsonElement deltaElement))
            {
                continue;
            }

            if (!deltaElement.TryGetProperty("type", out JsonElement deltaTypeElement)
                || !string.Equals(deltaTypeElement.GetString(), "text_delta", StringComparison.Ordinal))
            {
                continue;
            }

            if (!deltaElement.TryGetProperty("text", out JsonElement textChunkElement))
            {
                continue;
            }

            accumulatedResponseText.Append(textChunkElement.GetString());
            onStreamUpdate(new ChatStreamUpdate
            {
                FullText = accumulatedResponseText.ToString()
            });
        }

        return accumulatedResponseText.ToString();
    }

    private static List<object> BuildMessages(ChatRequest chatRequest)
    {
        List<object> messages = [];

        foreach (ConversationHistoryEntry conversationHistoryEntry in chatRequest.ConversationHistory)
        {
            messages.Add(new { role = "user", content = conversationHistoryEntry.UserPlaceholder });
            messages.Add(new { role = "assistant", content = conversationHistoryEntry.AssistantResponse });
        }

        List<object> contentBlocks = [];
        foreach (CompanionScreenCapture screenCapture in chatRequest.ScreenCaptures)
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

            contentBlocks.Add(new
            {
                type = "text",
                text = screenCapture.Label
            });
        }

        contentBlocks.Add(new
        {
            type = "text",
            text = chatRequest.UserPrompt
        });

        messages.Add(new
        {
            role = "user",
            content = contentBlocks
        });

        return messages;
    }
}
