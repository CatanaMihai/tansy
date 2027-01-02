using System.Text.Json;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Chat.Subscription;

// Reads what a reply changes about the review list, the unfinished tasks and the open guide. Anything unreadable is
// left out, because the answer itself matters more.
internal static class ProgressReplyReader
{
    public static ProgressChanges Read(JsonElement? review, JsonElement? tasks, JsonElement? quiz = null, JsonElement? practice = null, JsonElement? guide = null)
    {
        ReviewReply reviewReply = Deserialize<ReviewReply>(review) ?? new ReviewReply();
        TasksReply tasksReply = Deserialize<TasksReply>(tasks) ?? new TasksReply();
        return new ProgressChanges
        {
            ReviewItemsToAdd = (reviewReply.Add ?? [])
                .Where(item => item is not null && HasText(item.Question) && HasText(item.Answer))
                .Select(item => new NewReviewItem(item.Topic ?? "", item.Question!, item.Answer!, item.InDays))
                .ToList(),
            ReviewAnswers = (reviewReply.Answered ?? [])
                .Where(answer => answer is not null && HasText(answer.Id))
                .Select(answer => new ReviewAnswer(answer.Id!, answer.Correct))
                .ToList(),
            ReviewIdsToRemove = (reviewReply.Remove ?? []).Where(HasText).ToList(),
            HasOfferedReview = reviewReply.Offered,
            TasksToSave = (tasksReply.Save ?? [])
                .Where(task => task is not null && HasText(task.Title))
                .Select(task => new UnfinishedTask { Title = task.Title!, Done = task.Done ?? "", Next = task.Next ?? "" })
                .ToList(),
            TaskTitlesToFinish = (tasksReply.Finish ?? []).Where(HasText).ToList(),
            Quiz = QuizReplyReader.ReadQuiz(quiz),
            Practice = QuizReplyReader.ReadPractice(practice),
            Guide = ReadGuide(guide)
        };
    }

    private static StepGuideChange? ReadGuide(JsonElement? guide) =>
        Deserialize<GuideReply>(guide) is { } reply
            ? new StepGuideChange(reply.Title?.Trim() ?? "", (reply.Steps ?? []).Where(HasText).ToList(), reply.Step, reply.Finished, reply.Code?.Trim('\r', '\n'), reply.YouWrite)
            : null;

    private static bool HasText(string? text) => !string.IsNullOrWhiteSpace(text);

    private static T? Deserialize<T>(JsonElement? element) where T : class
    {
        if (element is not { ValueKind: JsonValueKind.Object } json)
        {
            return null;
        }

        try
        {
            return json.Deserialize<T>(ClaudeDesktopPlanningClient.JsonOptions);
        }
        catch (JsonException exception)
        {
            TansyWindowsLogger.Log($"ProgressReplyReader: left out {typeof(T).Name}: {exception.Message}");
            return null;
        }
    }

    private sealed class GuideReply
    {
        public string? Title { get; set; }
        public List<string>? Steps { get; set; }
        public int? Step { get; set; }
        public bool Finished { get; set; }
        public string? Code { get; set; }
        public bool? YouWrite { get; set; }
    }

    private sealed class ReviewReply
    {
        public List<ItemReply>? Add { get; set; }
        public List<AnswerReply>? Answered { get; set; }
        public List<string>? Remove { get; set; }
        public bool Offered { get; set; }
    }

    private sealed class ItemReply
    {
        public string? Topic { get; set; }
        public string? Question { get; set; }
        public string? Answer { get; set; }
        public int? InDays { get; set; }
    }

    private sealed class AnswerReply
    {
        public string? Id { get; set; }
        public bool Correct { get; set; }
    }

    private sealed class TasksReply
    {
        public List<TaskReply>? Save { get; set; }
        public List<string>? Finish { get; set; }
    }

    private sealed class TaskReply
    {
        public string? Title { get; set; }
        public string? Done { get; set; }
        public string? Next { get; set; }
    }
}
