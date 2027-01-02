using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Tv;

public sealed record NetflixTitle(string Id, string Name);

// Finds the number Netflix gives a film or series. Wikidata lists most of them and takes about a
// second. The rest are looked up on the web, which is slower.
public sealed class NetflixTitleFinder : IDisposable
{
    // Netflix leaves requests unanswered when several come within seconds.
    private static readonly TimeSpan NetflixPatience = TimeSpan.FromSeconds(5);

    private readonly Func<string, CancellationToken, Task<string>>? searchWeb;
    private readonly HttpClient httpClient;

    // searchWeb answers a question with a web search.
    public NetflixTitleFinder(Func<string, CancellationToken, Task<string>>? searchWeb = null, HttpMessageHandler? handler = null)
    {
        this.searchWeb = searchWeb;
        httpClient = new HttpClient(handler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(8) };
        // Wikidata blocks programs sooner when they do not say what they are.
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopAssistant/1.0");
    }

    // Null when it is not on Netflix, as far as can be told. Throws TvException when it could not be looked up.
    public async Task<NetflixTitle?> FindAsync(string name, int? year, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? listedIds = await FindInWikidataAsync(name, year, cancellationToken);
        foreach (string id in listedIds ?? [])
        {
            if (await ReadNetflixNameAsync(id, cancellationToken) is { } netflixName)
            {
                return new NetflixTitle(id, netflixName.Length > 0 ? netflixName : name);
            }
        }

        if (searchWeb is null)
        {
            return listedIds is null ? throw CreateLookUpProblem(name) : null;
        }

        string answer = await searchWeb(
            $"What is the number in the netflix.com/title/ address of \"{name}\"{(year is null ? "" : $" from {year}")}? Search for its Netflix page.",
            cancellationToken);
        TansyWindowsLogger.Log($"NetflixTitleFinder: the web says '{answer[..Math.Min(120, answer.Length)]}' for {name}.");
        if (listedIds is null && answer.Trim().Length == 0)
        {
            throw CreateLookUpProblem(name);
        }

        string foundId = Regex.Match(answer, @"(?<!\d)\d{8}(?!\d)").Value;
        if (foundId.Length == 0)
        {
            return null;
        }

        // The answer can be a guess, so Netflix's own page has to carry that name.
        string? foundName = await ReadNetflixNameAsync(foundId, cancellationToken);
        return foundName switch
        {
            "" => throw CreateLookUpProblem(name),
            not null when IsSameName(foundName, name) => new NetflixTitle(foundId, foundName),
            _ => null
        };
    }

    private static TvException CreateLookUpProblem(string name) => new($"I couldn't look up {name} just now. Try again in a minute.");

    // Null when Wikidata could not be asked.
    private async Task<IReadOnlyList<string>?> FindInWikidataAsync(string name, int? year, CancellationToken cancellationToken)
    {
        const string service = "https://www.wikidata.org/w/api.php?format=json&";
        // P1874 is the Netflix number.
        string search = Uri.EscapeDataString($"{Regex.Replace(name, @"[^\w\s'&-]", " ")} haswbstatement:P1874");
        JsonNode? found = await AskWikidataAsync($"{service}action=query&list=search&srlimit=15&srsearch={search}", "query", cancellationToken);
        if (found?["query"] is null)
        {
            return null;
        }

        string[] entityIds = (found["query"]?["search"] as JsonArray ?? [])
            .Select(result => LgTvConnection.ReadText(result?["title"]))
            .Where(id => id.Length > 0)
            .ToArray();
        if (entityIds.Length == 0)
        {
            return [];
        }

        JsonNode? details = await AskWikidataAsync(
            $"{service}action=wbgetentities&props=labels%7Caliases%7Cclaims&languages=en&ids={string.Join("%7C", entityIds)}",
            "entities",
            cancellationToken);
        if (details?["entities"] is null)
        {
            return null;
        }

        List<(string Id, bool HasYear)> matches = [];
        foreach (string entityId in entityIds)
        {
            JsonNode? entity = details["entities"]?[entityId];
            IEnumerable<string> names = (entity?["aliases"]?["en"] as JsonArray ?? [])
                .Append(entity?["labels"]?["en"])
                .Select(entry => LgTvConnection.ReadText(entry?["value"]));
            if (!names.Any(entry => IsSameName(entry, name)))
            {
                continue;
            }

            // When it came out, or when a series began.
            int[] years = ReadClaims(entity, "P577").Concat(ReadClaims(entity, "P580"))
                .Select(value => Regex.Match(LgTvConnection.ReadText((value as JsonObject)?["time"]), @"^\+(\d{4})").Groups[1].Value)
                .Where(text => text.Length > 0)
                .Select(int.Parse)
                .ToArray();
            bool hasYear = year is null || years.Length == 0 || years.Any(known => Math.Abs(known - year.Value) <= 1);
            matches.AddRange(ReadClaims(entity, "P1874")
                .Select(LgTvConnection.ReadText)
                .Where(id => Regex.IsMatch(id, @"^\d{6,10}$"))
                .Select(id => (id, hasYear)));
        }

        // The year can be misremembered, so a single film of that name is still the right one.
        return matches.Any(match => match.HasYear)
            ? matches.Where(match => match.HasYear).Select(match => match.Id).Distinct().ToList()
            : matches.Count == 1 ? [matches[0].Id] : [];
    }

    // Empty when Netflix could not be asked, and null when there is no such title.
    private async Task<string?> ReadNetflixNameAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            using CancellationTokenSource timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeLimit.CancelAfter(NetflixPatience);
            using HttpResponseMessage response = await httpClient.GetAsync(
                $"https://www.netflix.com/title/{id}",
                HttpCompletionOption.ResponseHeadersRead,
                timeLimit.Token);
            return response.StatusCode == HttpStatusCode.NotFound
                ? null
                : await ReadPageNameAsync(await response.Content.ReadAsStreamAsync(timeLimit.Token), timeLimit.Token);
        }
        catch (Exception exception) when (IsNetworkProblem(exception, cancellationToken))
        {
            TansyWindowsLogger.Log($"NetflixTitleFinder: Netflix did not answer about {id}: {exception.Message}");
            return "";
        }
    }

    // The name is near the top of a page of more than two million characters, so the rest is not fetched.
    private static async Task<string> ReadPageNameAsync(Stream page, CancellationToken cancellationToken)
    {
        using StreamReader reader = new(page, Encoding.UTF8);
        StringBuilder text = new();
        char[] buffer = new char[32768];
        int count;
        while ((count = await reader.ReadAsync(buffer, cancellationToken)) > 0)
        {
            text.Append(buffer, 0, count);
            Match name = Regex.Match(text.ToString(), "og:title\" content=\"(?:Watch )?([^\"|]+?)\\s*(?:\\||\")");
            if (name.Success)
            {
                return WebUtility.HtmlDecode(name.Groups[1].Value);
            }
        }

        return "";
    }

    // Problems can also arrive as an ordinary reply without the expected part, and are often gone a moment later.
    private async Task<JsonNode?> AskWikidataAsync(string address, string expectedPart, CancellationToken cancellationToken)
    {
        JsonNode? reply = await ReadJsonAsync(address, cancellationToken);
        if (reply?[expectedPart] is not null)
        {
            return reply;
        }

        string problem = reply?.ToJsonString() ?? "no reply";
        TansyWindowsLogger.Log($"NetflixTitleFinder: asking Wikidata again after: {problem[..Math.Min(200, problem.Length)]}");
        await Task.Delay(TimeSpan.FromSeconds(1.5), cancellationToken);
        return await ReadJsonAsync(address, cancellationToken);
    }

    private async Task<JsonNode?> ReadJsonAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            return JsonNode.Parse(await httpClient.GetStringAsync(address, cancellationToken));
        }
        catch (Exception exception) when (exception is JsonException || IsNetworkProblem(exception, cancellationToken))
        {
            TansyWindowsLogger.LogException("NetflixTitleFinder", exception);
            return null;
        }
    }

    private static IEnumerable<JsonNode?> ReadClaims(JsonNode? entity, string property) =>
        ((entity?["claims"] as JsonObject)?[property] as JsonArray ?? []).Select(claim => claim?["mainsnak"]?["datavalue"]?["value"]);

    private static bool IsNetworkProblem(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or IOException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    public static bool IsSameName(string first, string second) => Simplify(first) is { Length: > 0 } name && name == Simplify(second);

    // "The Office (U.S.)" and "office" are the same name.
    private static string Simplify(string name)
    {
        string text = Regex.Replace(name, @"\([^)]*\)", " ").Replace("&", " and ").Normalize(NormalizationForm.FormD).ToLowerInvariant();
        text = Regex.Replace(text, @"[\p{Mn}'’]", "");
        text = Regex.Replace(text, @"[^\p{L}\p{N}]+", " ").Trim();
        return Regex.Replace(text, "^the ", "");
    }

    public void Dispose() => httpClient.Dispose();
}
