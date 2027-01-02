using System.Text;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Progress;

// What Tansy keeps track of between conversations: what to revise, what is unfinished, and what
// it did on the computer.
public sealed class AssistantProgress
{
    public AssistantProgress(string directoryPath)
    {
        Reviews = new ReviewList(directoryPath);
        UnfinishedTasks = new UnfinishedTaskList(directoryPath);
        Quizzes = new QuizList(directoryPath);
        Actions = new ActionHistory(directoryPath);
        Guide = new StepGuideTracker(UnfinishedTasks);
    }

    public ReviewList Reviews { get; }
    public UnfinishedTaskList UnfinishedTasks { get; }
    public QuizList Quizzes { get; }
    public ActionHistory Actions { get; }
    public StepGuideTracker Guide { get; }

    public void Apply(ProgressChanges? changes)
    {
        if (changes is null)
        {
            return;
        }

        Reviews.Apply(changes);
        foreach (string title in changes.TaskTitlesToFinish)
        {
            UnfinishedTasks.Finish(title);
        }
        foreach (UnfinishedTask task in changes.TasksToSave)
        {
            UnfinishedTasks.Save(task);
        }
        if (changes.Practice is { } practice)
        {
            Quizzes.SetPracticeMaterial(practice.QuizId, practice.Content);
        }
        if (changes.Quiz is { } quiz)
        {
            Quizzes.Add(quiz);
        }
        if (changes.Guide is { } guide)
        {
            Guide.Apply(guide);
        }
    }

    // Anything missed comes back in the review list a few days later.
    public void FinishQuiz(string id)
    {
        Quizzes.Finish(id);
        if (Quizzes.Find(id) is { } quiz)
        {
            Reviews.Apply(new ProgressChanges
            {
                ReviewItemsToAdd = quiz.Questions
                    .Where(question => !question.IsCorrect)
                    .Select(question => new NewReviewItem(question.Topic, question.Question, $"{question.CorrectText}. {question.Explanation}".Trim(), null))
                    .ToList()
            });
        }
    }

    public string Describe()
    {
        StringBuilder description = new();
        AppendSection(description, "The guide that is open", Guide.Describe());
        AppendSection(description, "Review list", Reviews.Describe());
        AppendSection(description, "Quizzes", Quizzes.Describe());
        AppendSection(description, "Left unfinished", UnfinishedTasks.Describe());
        AppendSection(description, "What you did on the computer lately", Actions.Describe());
        return description.ToString().Trim();
    }

    private static void AppendSection(StringBuilder text, string heading, string content)
    {
        if (content.Length > 0)
        {
            text.AppendLine().AppendLine($"## {heading}").AppendLine(content.Trim());
        }
    }
}
