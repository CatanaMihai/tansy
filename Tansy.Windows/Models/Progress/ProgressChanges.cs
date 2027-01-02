namespace Tansy.Windows.Models.Progress;

// What a reply adds to or changes about the user's studying and unfinished tasks.
public sealed class ProgressChanges
{
    public IReadOnlyList<NewReviewItem> ReviewItemsToAdd { get; init; } = [];
    public IReadOnlyList<ReviewAnswer> ReviewAnswers { get; init; } = [];
    public IReadOnlyList<string> ReviewIdsToRemove { get; init; } = [];
    public bool HasOfferedReview { get; init; }
    public IReadOnlyList<UnfinishedTask> TasksToSave { get; init; } = [];
    public IReadOnlyList<string> TaskTitlesToFinish { get; init; } = [];
    public NewQuiz? Quiz { get; init; }
    public NewPractice? Practice { get; init; }
    public StepGuideChange? Guide { get; init; }
}

public sealed record NewReviewItem(string Topic, string Question, string Answer, int? InDays);

public sealed record NewQuiz(string Title, string Source, string? FollowsId, IReadOnlyList<QuizQuestion> Questions);

public sealed record NewPractice(string QuizId, string Content);

public sealed record ReviewAnswer(string Id, bool WasCorrect);
