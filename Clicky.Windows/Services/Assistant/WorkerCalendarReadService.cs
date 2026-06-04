using System.Net.Http;
using System.Net.Http.Json;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Services.Assistant;

public sealed class WorkerCalendarReadService : ICalendarReadService
{
    private readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly WorkerProxyOptions workerProxyOptions;

    public WorkerCalendarReadService(WorkerProxyOptions initializedWorkerProxyOptions)
    {
        workerProxyOptions = initializedWorkerProxyOptions;
    }

    public async Task<ConnectorReadResult> ReadAsync(string normalizedTranscript, CancellationToken cancellationToken)
    {
        if (!LooksLikeCalendarQuery(normalizedTranscript))
        {
            return new ConnectorReadResult { WasHandled = false };
        }

        try
        {
            HttpResponseMessage response = await httpClient.PostAsJsonAsync(
                workerProxyOptions.CalendarReadUrl,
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
                    SpokenResponse = payload?.SpokenResponse ?? "i couldn't read your calendar right now.",
                    Summary = payload?.Summary ?? $"calendar read failed with status {(int)response.StatusCode}."
                };
            }

            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = payload?.WasSuccessful ?? false,
                IsConnectorConfigured = payload?.IsConnectorConfigured ?? false,
                SpokenResponse = payload?.SpokenResponse ?? "i couldn't read your calendar right now.",
                Summary = payload?.Summary ?? "calendar read completed."
            };
        }
        catch
        {
            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = false,
                SpokenResponse = "i couldn't reach the calendar connector right now.",
                Summary = "calendar connector request failed"
            };
        }
    }

    private static bool LooksLikeCalendarQuery(string normalizedTranscript)
    {
        if (!normalizedTranscript.Contains("calendar", StringComparison.OrdinalIgnoreCase)
            && !normalizedTranscript.Contains("meeting", StringComparison.OrdinalIgnoreCase)
            && !normalizedTranscript.Contains("appointment", StringComparison.OrdinalIgnoreCase)
            && !normalizedTranscript.Contains("schedule", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return normalizedTranscript.Contains("today", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("tomorrow", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("next", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("free", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("after", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("on my calendar", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("in my calendar", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ConnectorReadResponseDto
    {
        public bool WasSuccessful { get; init; }
        public bool IsConnectorConfigured { get; init; }
        public string SpokenResponse { get; init; } = "";
        public string Summary { get; init; } = "";
    }
}
