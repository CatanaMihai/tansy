using System.Text.Json.Serialization;

namespace Tansy.Windows.Models.Progress;

// A multiple-choice quiz, with the answers given so far.
public sealed record Quiz
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    // The file it was made from, so that practice and follow-ups can go back to it.
    public string Source { get; init; } = "";
    // The quiz this one checks progress on.
    public string? FollowsId { get; init; }
    public DateTimeOffset MadeAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? FinishedAt { get; init; }
    public required IReadOnlyList<QuizQuestion> Questions { get; init; }
    public string PracticeMaterial { get; init; } = "";

    [JsonIgnore]
    public bool IsFinished => FinishedAt is not null;

    [JsonIgnore]
    public int CorrectCount => Questions.Count(question => question.IsCorrect);

    [JsonIgnore]
    public int AnsweredCount => Questions.Count(question => question.IsAnswered);

    [JsonIgnore]
    public IReadOnlyList<TopicResult> Topics => Questions
        .GroupBy(question => question.Topic.Trim(), StringComparer.OrdinalIgnoreCase)
        .Select(topic => new TopicResult(topic.Key, topic.Count(question => question.IsCorrect), topic.Count()))
        .OrderBy(topic => topic.Share)
        .ToList();
}

public sealed record QuizQuestion
{
    public const int DoNotKnow = -1;

    public required string Topic { get; init; }
    public required string Question { get; init; }
    public required IReadOnlyList<string> Options { get; init; }
    public required int CorrectOption { get; init; }
    public string Explanation { get; init; } = "";
    public int? ChosenOption { get; init; }

    [JsonIgnore]
    public bool IsAnswered => ChosenOption is not null;

    [JsonIgnore]
    public bool IsCorrect => ChosenOption == CorrectOption;

    [JsonIgnore]
    public string CorrectText => Options[CorrectOption];

    [JsonIgnore]
    public string ChosenText => ChosenOption is int option and >= 0 ? Options[option] : "I don't know";
}

public sealed record TopicResult(string Name, int CorrectCount, int QuestionCount)
{
    public double Share => (double)CorrectCount / QuestionCount;
}
