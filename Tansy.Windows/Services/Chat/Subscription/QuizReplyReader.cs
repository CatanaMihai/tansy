using System.Text.Json;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Chat.Subscription;

// Reads a quiz or practice material from a reply.
internal static class QuizReplyReader
{
    // Tells the model how to write a quiz that this class can read.
    public const string WritingGuide = """
        quiz: {"title": "Photosynthesis, chapter 4", "source": "full path of the file it is about, or empty", "follows": null, "questions": [{"topic": "Light reactions", "question": "...", "options": ["the right answer", "wrong", "wrong", "wrong"], "why": "..."}]}
        - The FIRST option is always the right one. Tansy shuffles them before showing them, so never refer to an option by its letter or place, and never use "all of the above" or "both".
        - Work each question out yourself before writing its answer. Exactly one option may be right, and no other may be arguable. Check every sum.
        - Wrong options are the mistakes a student really makes, and are as long and as precise as the right one, so that the right one does not stand out.
        - Test understanding: use small cases, numbers and "what happens if", not wording or trivia. The question makes sense on its own, without the lecture or the options.
        - topic is a short name shared by two or more questions, usually three or four topics in one quiz. Results are shown for each topic.
        - why says in one to three sentences why the right answer is right, and what the likeliest mistake gets wrong.
        - question, options and why may use **bold**, `code` and $formulas$ in the markup set out under Notes, but no blocks or line breaks.
        - follows is the id of the earlier quiz when this one checks whether they have improved. Then use new questions, never the same ones in other words with the same numbers. Give about two thirds to the topics they got wrong and the rest to the others. Copy the topic names exactly, because the scores are compared by topic.
        practice: {"quizId": "q1", "content": "..."}
        - Teaches what they got wrong in that quiz, in the markup set out under Notes, with a main section for each weak topic. For each: the idea in plain words, why the answer they chose is tempting and wrong, a worked example with new numbers, and a question to try in a "> [!TRY]" box with its answer further down. Leave out what they already know.
        """;

    public static NewQuiz? ReadQuiz(JsonElement? element)
    {
        if (Deserialize<QuizReply>(element) is not { } reply)
        {
            return null;
        }

        List<QuizQuestion> questions = (reply.Questions ?? []).Select(ReadQuestion).OfType<QuizQuestion>().ToList();
        return questions.Count == 0 ? null : new NewQuiz(
            string.IsNullOrWhiteSpace(reply.Title) ? "Quiz" : reply.Title.Trim(),
            reply.Source?.Trim() ?? "",
            reply.Follows,
            questions);
    }

    public static NewPractice? ReadPractice(JsonElement? element) =>
        Deserialize<PracticeReply>(element) is { } reply && !string.IsNullOrWhiteSpace(reply.QuizId) && !string.IsNullOrWhiteSpace(reply.Content)
            ? new NewPractice(reply.QuizId.Trim(), reply.Content)
            : null;

    private static QuizQuestion? ReadQuestion(QuestionReply? reply)
    {
        string[] options = (reply?.Options ?? []).Where(option => !string.IsNullOrWhiteSpace(option)).Select(option => option.Trim()).Distinct().ToArray();
        if (string.IsNullOrWhiteSpace(reply?.Question) || options.Length < 2)
        {
            return null;
        }

        string rightAnswer = options[0];
        Random.Shared.Shuffle(options);
        return new QuizQuestion
        {
            Topic = string.IsNullOrWhiteSpace(reply.Topic) ? "General" : reply.Topic.Trim(),
            Question = reply.Question.Trim(),
            Options = options,
            CorrectOption = Array.IndexOf(options, rightAnswer),
            Explanation = reply.Why?.Trim() ?? ""
        };
    }

    private static T? Deserialize<T>(JsonElement? element) where T : class
    {
        try
        {
            return element is { ValueKind: JsonValueKind.Object } json ? json.Deserialize<T>(ClaudeDesktopPlanningClient.JsonOptions) : null;
        }
        catch (JsonException exception)
        {
            TansyWindowsLogger.Log($"QuizReplyReader: left out {typeof(T).Name}: {exception.Message}");
            return null;
        }
    }

    private sealed class QuizReply
    {
        public string? Title { get; set; }
        public string? Source { get; set; }
        public string? Follows { get; set; }
        public List<QuestionReply?>? Questions { get; set; }
    }

    private sealed class QuestionReply
    {
        public string? Topic { get; set; }
        public string? Question { get; set; }
        public List<string>? Options { get; set; }
        public string? Why { get; set; }
    }

    private sealed class PracticeReply
    {
        public string? QuizId { get; set; }
        public string? Content { get; set; }
    }
}
