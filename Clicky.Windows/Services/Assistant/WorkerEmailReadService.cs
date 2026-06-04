using System.Net.Http;
using System.Net.Http.Json;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Services.Assistant;

public sealed class WorkerEmailReadService : IEmailReadService
{
    private readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly WorkerProxyOptions workerProxyOptions;

    public WorkerEmailReadService(WorkerProxyOptions initializedWorkerProxyOptions)
    {
        workerProxyOptions = initializedWorkerProxyOptions;
    }

    public async Task<ConnectorReadResult> ReadAsync(string normalizedTranscript, CancellationToken cancellationToken)
    {
        if (!LooksLikeEmailQuery(normalizedTranscript))
        {
            return new ConnectorReadResult { WasHandled = false };
        }

        try
        {
            HttpResponseMessage response = await httpClient.PostAsJsonAsync(
                workerProxyOptions.EmailReadUrl,
                new
                {
                    query = normalizedTranscript,
                    localDate = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"),
                    timeZone = TimeZoneInfo.Local.Id
                },
                cancellationToken);

            ConnectorReadResponseDto? payload = await response.Content.ReadFromJsonAsync<ConnectorReadResponseDto>(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new ConnectorReadResult
                {
                    WasHandled = true,
                    WasSuccessful = false,
                    SpokenResponse = payload?.SpokenResponse ?? "i couldn't read your email right now.",
                    Summary = payload?.Summary ?? $"email read failed with status {(int)response.StatusCode}."
                };
            }

            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = payload?.WasSuccessful ?? false,
                IsConnectorConfigured = payload?.IsConnectorConfigured ?? false,
                SpokenResponse = payload?.SpokenResponse ?? "i couldn't read your email right now.",
                Summary = payload?.Summary ?? "email read completed."
            };
        }
        catch
        {
            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = false,
                SpokenResponse = "i couldn't reach the email connector right now.",
                Summary = "email connector request failed"
            };
        }
    }

    private static bool LooksLikeEmailQuery(string normalizedTranscript)
    {
        if (!normalizedTranscript.Contains("email", StringComparison.OrdinalIgnoreCase)
            && !normalizedTranscript.Contains("mail", StringComparison.OrdinalIgnoreCase)
            && !normalizedTranscript.Contains("inbox", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return normalizedTranscript.Contains("unread", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("new", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("important", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("from ", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("any", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("today", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ConnectorReadResponseDto
    {
        public bool WasSuccessful { get; init; }
        public bool IsConnectorConfigured { get; init; }
        public string SpokenResponse { get; init; } = "";
        public string Summary { get; init; } = "";
    }
}
