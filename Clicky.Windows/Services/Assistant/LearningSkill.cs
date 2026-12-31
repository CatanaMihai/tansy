using System.Net.Http;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Services.Assistant;

public sealed class LearningSkill : ILearningSkill
{
    private readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string baseUrl;

    // per-conversation state
    private int? currentSessionId;
    private string? currentSessionTitle;
    private DateTime? sessionStartTime;

    // topics cache
    private List<TopicDto> topicsCache = [];
    private DateTime? topicsCacheTime;

    public LearningSkill(LifeTrackerOptions options)
    {
        baseUrl = options.LearningBaseUrl;
    }

    public async Task<ConnectorReadResult> HandleAsync(string normalizedTranscript, CancellationToken cancellationToken)
    {
        if (!LooksLikeLearningRequest(normalizedTranscript))
        {
            return new ConnectorReadResult { WasHandled = false };
        }

        if (!await IsLifeTrackerRunningAsync(cancellationToken))
        {
            // Let the assistant answer instead of reading out a server error.
            return new ConnectorReadResult { WasHandled = false };
        }

        try
        {
            if (LooksLikeStats(normalizedTranscript))
                return await HandleStatsAsync(cancellationToken);

            if (LooksLikeWhatDidILearn(normalizedTranscript))
                return await HandleTodaySummaryAsync(cancellationToken);

            if (LooksLikeStartSession(normalizedTranscript))
                return await HandleStartSessionAsync(normalizedTranscript, cancellationToken);

            if (LooksLikeCompleteSession(normalizedTranscript))
                return await HandleCompleteSessionAsync(cancellationToken);

            if (LooksLikeCompleteReviewItem(normalizedTranscript))
                return await HandleCompleteReviewItemAsync(normalizedTranscript, cancellationToken);

            if (LooksLikeCreateReviewItem(normalizedTranscript))
                return await HandleCreateReviewItemAsync(normalizedTranscript, cancellationToken);

            if (LooksLikeTopicQuery(normalizedTranscript))
                return await HandleTopicQueryAsync(normalizedTranscript, cancellationToken);

            if (LooksLikeAppendNote(normalizedTranscript))
                return await HandleAppendNoteAsync(normalizedTranscript, cancellationToken);

            if (LooksLikeAddNote(normalizedTranscript))
                return await HandleAddNoteAsync(normalizedTranscript, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = false,
                SpokenResponse = "i can't reach your life tracker. is the backend running? start it with: uvicorn scripts.api.main:app --reload --port 8001",
                Summary = "life tracker api unreachable"
            };
        }
        catch (TaskCanceledException)
        {
            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = false,
                SpokenResponse = "your life tracker took too long to respond.",
                Summary = "life tracker request timed out"
            };
        }

        return new ConnectorReadResult { WasHandled = false };
    }

    private async Task<bool> IsLifeTrackerRunningAsync(CancellationToken cancellationToken)
    {
        Uri lifeTrackerUri = new(baseUrl);
        using TcpClient connection = new();
        try
        {
            using CancellationTokenSource connectionTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectionTimeout.CancelAfter(TimeSpan.FromMilliseconds(300));
            await connection.ConnectAsync(lifeTrackerUri.Host, lifeTrackerUri.Port, connectionTimeout.Token);
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is (SocketException or OperationCanceledException))
        {
            return false;
        }
    }

    // ── add_learning_note ─────────────────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleAddNoteAsync(string transcript, CancellationToken ct)
    {
        string content = ExtractNoteContent(transcript);
        string noteType = InferNoteType(transcript);

        NoteDto note = await PostNoteAsync(content, noteType, sessionId: null, ct);

        if (currentSessionId is null && note.SessionId.HasValue)
        {
            currentSessionId = note.SessionId;
        }

        string typeLabel = noteType == "takeaway" ? "takeaway" : noteType.Replace('_', ' ');
        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = $"got it — {typeLabel} saved.",
            Summary = $"learning skill: note saved (type={noteType})"
        };
    }

    // ── append_note_to_session ────────────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleAppendNoteAsync(string transcript, CancellationToken ct)
    {
        string content = ExtractNoteContent(transcript);
        string noteType = InferNoteType(transcript);

        int? sessionId = currentSessionId;
        if (sessionId is null)
        {
            sessionId = await ResolveOrCreateTodaySessionIdAsync(ct);
        }

        await PostNoteAsync(content, noteType, sessionId, ct);

        string displayTitle = currentSessionTitle ?? "today's session";
        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = $"added to '{displayTitle}'.",
            Summary = "learning skill: note appended to session"
        };
    }

    // ── what_did_i_learn_today ────────────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleTodaySummaryAsync(CancellationToken ct)
    {
        TodayDto today = await httpClient.GetFromJsonAsync<TodayDto>($"{baseUrl}/today", ct)
            ?? new TodayDto();

        if (today.Sessions.Count == 0)
        {
            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = true,
                SpokenResponse = "you haven't logged any learning today yet.",
                Summary = "learning skill: today summary — no sessions"
            };
        }

        List<string> parts = [];
        foreach (SessionDto session in today.Sessions)
        {
            int noteCount = session.NoteCount;
            string durationPart = session.DurationMinutes.HasValue ? $", {session.DurationMinutes} min" : "";
            parts.Add($"'{session.Title}' ({noteCount} notes{durationPart})");
        }

        string sessionList = string.Join(" and ", parts);
        string reviewPart = today.ReviewItemsDue.Count > 0
            ? $" {today.ReviewItemsDue.Count} review item{(today.ReviewItemsDue.Count == 1 ? "" : "s")} due."
            : "";

        string response = $"today you had {today.Sessions.Count} session{(today.Sessions.Count == 1 ? "" : "s")} — {sessionList}.{reviewPart}";

        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = response,
            Summary = "learning skill: today summary"
        };
    }

    // ── start_learning_session ────────────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleStartSessionAsync(string transcript, CancellationToken ct)
    {
        string title = ExtractSessionTitle(transcript);
        string learningType = ExtractLearningType(transcript);
        string? topicName = ExtractTopicName(transcript);

        var body = new
        {
            title,
            topic_name = topicName,
            learning_type = learningType,
            date = DateTime.Now.ToString("yyyy-MM-dd")
        };

        HttpResponseMessage response = await httpClient.PostAsJsonAsync($"{baseUrl}/today/session", body, ct);
        SessionDto? session = await response.Content.ReadFromJsonAsync<SessionDto>(ct);

        if (session is not null)
        {
            currentSessionId = session.Id;
            currentSessionTitle = session.Title;
            sessionStartTime = DateTime.Now;
        }

        string displayTitle = session?.Title ?? title;
        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = response.IsSuccessStatusCode,
            SpokenResponse = $"started '{displayTitle}'. i'll attach your notes to this session.",
            Summary = "learning skill: session started"
        };
    }

    // ── complete_session ──────────────────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleCompleteSessionAsync(CancellationToken ct)
    {
        int? sessionId = currentSessionId;
        if (sessionId is null)
        {
            sessionId = await ResolveActiveTodaySessionIdAsync(ct);
        }

        if (sessionId is null)
        {
            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = false,
                SpokenResponse = "i don't see an active learning session to close.",
                Summary = "learning skill: no active session to complete"
            };
        }

        int? durationMinutes = null;
        if (sessionStartTime.HasValue)
        {
            durationMinutes = (int)Math.Round((DateTime.Now - sessionStartTime.Value).TotalMinutes);
        }

        var body = new
        {
            status = "completed",
            ended_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            duration_minutes = durationMinutes
        };

        await httpClient.PatchAsJsonAsync($"{baseUrl}/sessions/{sessionId}", body, ct);

        string durationText = durationMinutes.HasValue ? $" you studied for {durationMinutes} minutes." : "";
        string displayTitle = currentSessionTitle ?? "session";

        currentSessionId = null;
        currentSessionTitle = null;
        sessionStartTime = null;

        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = $"'{displayTitle}' closed.{durationText}",
            Summary = "learning skill: session completed"
        };
    }

    // ── show_recent_notes_for_topic ───────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleTopicQueryAsync(string transcript, CancellationToken ct)
    {
        string topicQuery = ExtractTopicQueryTerm(transcript);
        List<TopicDto> topics = await GetTopicsCachedAsync(ct);

        int? matchedTopicId = FuzzyMatchTopic(topics, topicQuery);

        List<NoteDto> notes;
        if (matchedTopicId.HasValue)
        {
            notes = await httpClient.GetFromJsonAsync<List<NoteDto>>(
                $"{baseUrl}/notes?topic_id={matchedTopicId}&limit=10", ct) ?? [];
        }
        else
        {
            notes = await httpClient.GetFromJsonAsync<List<NoteDto>>(
                $"{baseUrl}/notes?search={Uri.EscapeDataString(topicQuery)}&limit=10", ct) ?? [];
        }

        if (notes.Count == 0)
        {
            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = true,
                SpokenResponse = $"i didn't find any notes about {topicQuery}.",
                Summary = "learning skill: topic query — no notes"
            };
        }

        List<string> summaryParts = notes
            .Take(3)
            .Select(n => TruncateAt(n.Content, 80))
            .ToList();

        string response = notes.Count == 1
            ? $"1 note on {topicQuery}: {summaryParts[0]}"
            : $"{notes.Count} notes on {topicQuery}. recent ones: {string.Join(". ", summaryParts)}";

        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = response,
            Summary = $"learning skill: topic query ({notes.Count} notes)"
        };
    }

    // ── create_review_item ────────────────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleCreateReviewItemAsync(string transcript, CancellationToken ct)
    {
        string content = ExtractReviewContent(transcript);
        string priority = InferReviewPriority(transcript);
        string dueDate = priority == "high"
            ? DateTime.Now.AddDays(1).ToString("yyyy-MM-dd")
            : DateTime.Now.AddDays(7).ToString("yyyy-MM-dd");

        var body = new
        {
            content,
            session_id = currentSessionId,
            priority,
            due_date = dueDate
        };

        await httpClient.PostAsJsonAsync($"{baseUrl}/review-items", body, ct);

        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = $"added to your review queue, due {dueDate}.",
            Summary = "learning skill: review item created"
        };
    }

    // ── complete_review_item ──────────────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleCompleteReviewItemAsync(string transcript, CancellationToken ct)
    {
        List<ReviewItemDto> items = await httpClient.GetFromJsonAsync<List<ReviewItemDto>>(
            $"{baseUrl}/review-items?is_completed=false&limit=50", ct) ?? [];

        string searchTerm = ExtractReviewCompletionTarget(transcript);
        ReviewItemDto? match = FuzzyMatchReviewItem(items, searchTerm);

        if (match is null)
        {
            return new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = false,
                SpokenResponse = "i couldn't find a matching review item.",
                Summary = "learning skill: review item not found"
            };
        }

        await httpClient.PatchAsJsonAsync($"{baseUrl}/review-items/{match.Id}/complete", new { }, ct);

        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = $"marked as done: '{TruncateAt(match.Content, 60)}'.",
            Summary = "learning skill: review item completed"
        };
    }

    // ── learning_stats ────────────────────────────────────────────────────────

    private async Task<ConnectorReadResult> HandleStatsAsync(CancellationToken ct)
    {
        StatsDto stats = await httpClient.GetFromJsonAsync<StatsDto>($"{baseUrl}/stats", ct)
            ?? new StatsDto();

        string streakText = stats.StreakDays == 1 ? "1-day streak" : $"{stats.StreakDays}-day streak";
        string response = $"you're on a {streakText}. this week: {stats.SessionsThisWeek} session{(stats.SessionsThisWeek == 1 ? "" : "s")}, {stats.MinutesThisWeek} minutes, {stats.NotesThisWeek} notes.";

        return new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = response,
            Summary = "learning skill: stats"
        };
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private async Task<NoteDto> PostNoteAsync(string content, string noteType, int? sessionId, CancellationToken ct)
    {
        var body = new
        {
            content,
            note_type = noteType,
            source = "clicky",
            session_id = sessionId
        };

        HttpResponseMessage response = await httpClient.PostAsJsonAsync($"{baseUrl}/notes", body, ct);
        return await response.Content.ReadFromJsonAsync<NoteDto>(ct) ?? new NoteDto();
    }

    private async Task<int?> ResolveActiveTodaySessionIdAsync(CancellationToken ct)
    {
        TodayDto today = await httpClient.GetFromJsonAsync<TodayDto>($"{baseUrl}/today", ct) ?? new TodayDto();
        SessionDto? active = today.Sessions.FirstOrDefault(s => s.Status == "active");
        if (active is not null)
        {
            currentSessionId = active.Id;
            currentSessionTitle = active.Title;
        }
        return active?.Id;
    }

    private async Task<int?> ResolveOrCreateTodaySessionIdAsync(CancellationToken ct)
    {
        int? existing = await ResolveActiveTodaySessionIdAsync(ct);
        if (existing.HasValue) return existing;

        var body = new
        {
            title = "Learning session",
            learning_type = "reading",
            date = DateTime.Now.ToString("yyyy-MM-dd")
        };

        HttpResponseMessage response = await httpClient.PostAsJsonAsync($"{baseUrl}/today/session", body, ct);
        SessionDto? session = await response.Content.ReadFromJsonAsync<SessionDto>(ct);
        if (session is not null)
        {
            currentSessionId = session.Id;
            currentSessionTitle = session.Title;
        }
        return session?.Id;
    }

    private async Task<List<TopicDto>> GetTopicsCachedAsync(CancellationToken ct)
    {
        if (topicsCacheTime.HasValue && (DateTime.Now - topicsCacheTime.Value).TotalMinutes < 10 && topicsCache.Count > 0)
        {
            return topicsCache;
        }

        topicsCache = await httpClient.GetFromJsonAsync<List<TopicDto>>($"{baseUrl}/topics", ct) ?? [];
        topicsCacheTime = DateTime.Now;
        return topicsCache;
    }

    private static int? FuzzyMatchTopic(List<TopicDto> topics, string query)
    {
        string q = query.ToLowerInvariant();
        TopicDto? exact = topics.FirstOrDefault(t => t.Name.Equals(query, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.Id;

        TopicDto? contains = topics.FirstOrDefault(t => t.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || q.Contains(t.Name.ToLowerInvariant(), StringComparison.Ordinal));
        return contains?.Id;
    }

    private static ReviewItemDto? FuzzyMatchReviewItem(List<ReviewItemDto> items, string query)
    {
        string q = query.ToLowerInvariant();
        return items
            .Select(item => (item, score: FuzzyScore(item.Content.ToLowerInvariant(), q)))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .Select(x => x.item)
            .FirstOrDefault();
    }

    private static int FuzzyScore(string text, string query)
    {
        string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Count(w => w.Length > 3 && text.Contains(w, StringComparison.Ordinal));
    }

    private static string TruncateAt(string text, int maxLength)
    {
        if (text.Length <= maxLength) return text;
        return text[..maxLength].TrimEnd() + "…";
    }

    // ── intent detection ──────────────────────────────────────────────────────

    private static bool LooksLikeLearningRequest(string t)
    {
        return t.Contains("note", StringComparison.OrdinalIgnoreCase)
            || t.Contains("learn", StringComparison.OrdinalIgnoreCase)
            || t.Contains("study", StringComparison.OrdinalIgnoreCase)
            || t.Contains("session", StringComparison.OrdinalIgnoreCase)
            || t.Contains("review", StringComparison.OrdinalIgnoreCase)
            || t.Contains("streak", StringComparison.OrdinalIgnoreCase)
            || t.Contains("studied", StringComparison.OrdinalIgnoreCase)
            || t.Contains("write down", StringComparison.OrdinalIgnoreCase)
            || t.Contains("remember that", StringComparison.OrdinalIgnoreCase)
            || t.Contains("i learned", StringComparison.OrdinalIgnoreCase)
            || t.Contains("what do i know", StringComparison.OrdinalIgnoreCase)
            || t.Contains("notes about", StringComparison.OrdinalIgnoreCase)
            || t.Contains("notes on", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeAddNote(string t)
    {
        return t.Contains("note that", StringComparison.OrdinalIgnoreCase)
            || t.Contains("add a note", StringComparison.OrdinalIgnoreCase)
            || t.Contains("add note", StringComparison.OrdinalIgnoreCase)
            || t.Contains("i learned that", StringComparison.OrdinalIgnoreCase)
            || t.Contains("remember that", StringComparison.OrdinalIgnoreCase)
            || t.Contains("write down", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeAppendNote(string t)
    {
        return t.Contains("append", StringComparison.OrdinalIgnoreCase)
            || t.Contains("add to my session", StringComparison.OrdinalIgnoreCase)
            || t.Contains("add to current session", StringComparison.OrdinalIgnoreCase)
            || t.Contains("add this to", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeWhatDidILearn(string t)
    {
        return t.Contains("what did i learn", StringComparison.OrdinalIgnoreCase)
            || t.Contains("learning summary", StringComparison.OrdinalIgnoreCase)
            || t.Contains("today's notes", StringComparison.OrdinalIgnoreCase)
            || t.Contains("what have i studied", StringComparison.OrdinalIgnoreCase)
            || (t.Contains("what", StringComparison.OrdinalIgnoreCase) && t.Contains("studied", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeStartSession(string t)
    {
        return t.Contains("start studying", StringComparison.OrdinalIgnoreCase)
            || t.Contains("start a session", StringComparison.OrdinalIgnoreCase)
            || t.Contains("start learning", StringComparison.OrdinalIgnoreCase)
            || t.Contains("i'm going to study", StringComparison.OrdinalIgnoreCase)
            || t.Contains("begin learning", StringComparison.OrdinalIgnoreCase)
            || t.Contains("begin studying", StringComparison.OrdinalIgnoreCase)
            || (t.StartsWith("start", StringComparison.OrdinalIgnoreCase) && t.Contains("session", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeCompleteSession(string t)
    {
        return t.Contains("done studying", StringComparison.OrdinalIgnoreCase)
            || t.Contains("finished studying", StringComparison.OrdinalIgnoreCase)
            || t.Contains("end session", StringComparison.OrdinalIgnoreCase)
            || t.Contains("close session", StringComparison.OrdinalIgnoreCase)
            || t.Contains("finish session", StringComparison.OrdinalIgnoreCase)
            || t == "done studying"
            || t == "done learning";
    }

    private static bool LooksLikeCreateReviewItem(string t)
    {
        return t.Contains("remind me to review", StringComparison.OrdinalIgnoreCase)
            || t.Contains("add to review queue", StringComparison.OrdinalIgnoreCase)
            || t.Contains("i need to revisit", StringComparison.OrdinalIgnoreCase)
            || t.Contains("follow up on", StringComparison.OrdinalIgnoreCase)
            || t.Contains("need to review", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeCompleteReviewItem(string t)
    {
        return t.Contains("i reviewed", StringComparison.OrdinalIgnoreCase)
            || t.Contains("mark as done", StringComparison.OrdinalIgnoreCase)
            || t.Contains("mark as reviewed", StringComparison.OrdinalIgnoreCase)
            || (t.Contains("done with", StringComparison.OrdinalIgnoreCase) && t.Contains("review", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeTopicQuery(string t)
    {
        return t.Contains("what do i know about", StringComparison.OrdinalIgnoreCase)
            || t.Contains("recent notes on", StringComparison.OrdinalIgnoreCase)
            || t.Contains("show notes about", StringComparison.OrdinalIgnoreCase)
            || t.Contains("notes about", StringComparison.OrdinalIgnoreCase)
            || t.Contains("notes on", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeStats(string t)
    {
        return t.Contains("streak", StringComparison.OrdinalIgnoreCase)
            || t.Contains("learning stats", StringComparison.OrdinalIgnoreCase)
            || (t.Contains("how much", StringComparison.OrdinalIgnoreCase) && t.Contains("studied", StringComparison.OrdinalIgnoreCase))
            || t.Contains("how many sessions", StringComparison.OrdinalIgnoreCase);
    }

    // ── content extraction ────────────────────────────────────────────────────

    private static string ExtractNoteContent(string transcript)
    {
        string[] prefixes =
        [
            "note that ", "add a note: ", "add a note ", "add note: ", "add note ",
            "i learned that ", "remember that ", "write down "
        ];

        foreach (string prefix in prefixes)
        {
            if (transcript.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return transcript[prefix.Length..].Trim();
            }
        }

        // "append: <content>" or "add this to current session: <content>"
        int colonIdx = transcript.IndexOf(':', StringComparison.Ordinal);
        if (colonIdx >= 0 && colonIdx < transcript.Length - 1)
        {
            return transcript[(colonIdx + 1)..].Trim();
        }

        return transcript.Trim();
    }

    private static string InferNoteType(string transcript)
    {
        string t = transcript.ToLowerInvariant();
        if (t.Contains("confused about") || t.Contains("don't understand") || t.Contains("what is") || t.Contains("?"))
            return "question";
        if (t.Contains("idea:") || t.Contains("what if") || t.Contains("maybe we could"))
            return "idea";
        if (t.Contains("follow up on") || t.Contains("revisit") || t.Contains("review"))
            return "follow_up";
        if (t.Contains("summary") || t.Contains("summarize"))
            return "summary";
        return "takeaway";
    }

    private static string ExtractSessionTitle(string transcript)
    {
        string[] patterns = ["start studying ", "start a session on ", "start learning ", "begin learning ", "begin studying "];
        foreach (string p in patterns)
        {
            if (transcript.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                string remainder = transcript[p.Length..].Trim();
                return ToTitleCase(remainder.TrimEnd('.'));
            }
        }

        // "start a reading session on system design"
        if (transcript.Contains(" session ", StringComparison.OrdinalIgnoreCase))
        {
            int onIdx = transcript.IndexOf(" on ", StringComparison.OrdinalIgnoreCase);
            if (onIdx >= 0)
            {
                return ToTitleCase(transcript[(onIdx + 4)..].Trim().TrimEnd('.'));
            }
        }

        return "Learning session";
    }

    private static string ExtractLearningType(string transcript)
    {
        string t = transcript.ToLowerInvariant();
        if (t.Contains("video")) return "video";
        if (t.Contains("coding") || t.Contains("code")) return "coding";
        if (t.Contains("project")) return "project";
        if (t.Contains("course")) return "course";
        if (t.Contains("practice")) return "practice";
        if (t.Contains("reading") || t.Contains("read")) return "reading";
        return "reading";
    }

    private static string? ExtractTopicName(string transcript)
    {
        int onIdx = transcript.IndexOf(" on ", StringComparison.OrdinalIgnoreCase);
        if (onIdx >= 0)
        {
            string remainder = transcript[(onIdx + 4)..].Trim().TrimEnd('.');
            // strip learning type words
            foreach (string typeWord in new[] { "reading", "video", "coding", "project", "practice", "course" })
            {
                if (remainder.StartsWith(typeWord + " ", StringComparison.OrdinalIgnoreCase))
                {
                    remainder = remainder[(typeWord.Length + 1)..].Trim();
                }
            }
            return string.IsNullOrWhiteSpace(remainder) ? null : remainder;
        }
        return null;
    }

    private static string ExtractTopicQueryTerm(string transcript)
    {
        string[] prefixes = ["what do i know about ", "recent notes on ", "show notes about ", "notes about ", "notes on "];
        foreach (string p in prefixes)
        {
            if (transcript.Contains(p, StringComparison.OrdinalIgnoreCase))
            {
                int idx = transcript.IndexOf(p, StringComparison.OrdinalIgnoreCase);
                return transcript[(idx + p.Length)..].Trim().TrimEnd('?', '.');
            }
        }
        return transcript.Trim();
    }

    private static string ExtractReviewContent(string transcript)
    {
        string[] prefixes = ["remind me to review ", "add to review queue: ", "i need to revisit ", "follow up on ", "need to review "];
        foreach (string p in prefixes)
        {
            if (transcript.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                return transcript[p.Length..].Trim().TrimEnd('.');
            }
        }
        return transcript.Trim();
    }

    private static string InferReviewPriority(string transcript)
    {
        string t = transcript.ToLowerInvariant();
        if (t.Contains("urgent") || t.Contains("asap") || t.Contains("high priority"))
            return "high";
        if (t.Contains("low priority") || t.Contains("whenever"))
            return "low";
        return "normal";
    }

    private static string ExtractReviewCompletionTarget(string transcript)
    {
        string[] prefixes = ["i reviewed ", "mark as done: ", "mark as reviewed: ", "done with "];
        foreach (string p in prefixes)
        {
            if (transcript.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                return transcript[p.Length..].Trim().TrimEnd('.');
            }
        }
        return transcript.Trim();
    }

    private static string ToTitleCase(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    // ── DTOs ──────────────────────────────────────────────────────────────────

    private sealed class TodayDto
    {
        [JsonPropertyName("sessions")]
        public List<SessionDto> Sessions { get; init; } = [];

        [JsonPropertyName("review_items_due")]
        public List<ReviewItemDto> ReviewItemsDue { get; init; } = [];
    }

    private sealed class SessionDto
    {
        [JsonPropertyName("id")]
        public int Id { get; init; }

        [JsonPropertyName("title")]
        public string Title { get; init; } = "";

        [JsonPropertyName("status")]
        public string Status { get; init; } = "";

        [JsonPropertyName("duration_minutes")]
        public int? DurationMinutes { get; init; }

        [JsonPropertyName("note_count")]
        public int NoteCount { get; init; }
    }

    private sealed class NoteDto
    {
        [JsonPropertyName("id")]
        public int Id { get; init; }

        [JsonPropertyName("session_id")]
        public int? SessionId { get; init; }

        [JsonPropertyName("content")]
        public string Content { get; init; } = "";
    }

    private sealed class TopicDto
    {
        [JsonPropertyName("id")]
        public int Id { get; init; }

        [JsonPropertyName("name")]
        public string Name { get; init; } = "";
    }

    private sealed class ReviewItemDto
    {
        [JsonPropertyName("id")]
        public int Id { get; init; }

        [JsonPropertyName("content")]
        public string Content { get; init; } = "";
    }

    private sealed class StatsDto
    {
        [JsonPropertyName("streak_days")]
        public int StreakDays { get; init; }

        [JsonPropertyName("sessions_this_week")]
        public int SessionsThisWeek { get; init; }

        [JsonPropertyName("minutes_this_week")]
        public int MinutesThisWeek { get; init; }

        [JsonPropertyName("notes_this_week")]
        public int NotesThisWeek { get; init; }
    }
}
