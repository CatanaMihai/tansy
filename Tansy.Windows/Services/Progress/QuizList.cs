using System.Text;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Progress;

// The quizzes that were made, newest last, with their answers and practice material.
public sealed class QuizList
{
    private const int MaximumQuizCount = 60;

    private readonly JsonListFile<Quiz> file;
    private readonly object quizzesLock = new();
    private List<Quiz> quizzes;

    public event Action? Changed;
    public event Action<Quiz>? QuizMade;
    public event Action<Quiz>? PracticeMade;

    // What the Quizzes screen is showing, so that "give me a hint" and "practise this" are understood.
    public string? OpenQuizId { get; set; }
    public int? OpenQuestionIndex { get; set; }

    public QuizList(string directoryPath)
    {
        file = new JsonListFile<Quiz>(directoryPath, "quizzes.json");
        quizzes = file.Load();
    }

    public IReadOnlyList<Quiz> Quizzes
    {
        get
        {
            lock (quizzesLock)
            {
                return quizzes.ToList();
            }
        }
    }

    public Quiz? Find(string? id) => Quizzes.FirstOrDefault(quiz => quiz.Id == id);

    public void Add(NewQuiz newQuiz)
    {
        Quiz? added = null;
        Change(current =>
        {
            int lastNumber = current.Select(quiz => int.TryParse(quiz.Id.TrimStart('q'), out int number) ? number : 0).DefaultIfEmpty().Max();
            added = new Quiz
            {
                Id = $"q{lastNumber + 1}",
                Title = newQuiz.Title,
                Source = newQuiz.Source,
                FollowsId = current.Any(quiz => quiz.Id == newQuiz.FollowsId) ? newQuiz.FollowsId : null,
                Questions = newQuiz.Questions
            };
            return current.Append(added).TakeLast(MaximumQuizCount).ToList();
        });
        QuizMade?.Invoke(added!);
    }

    public void Answer(string id, int questionIndex, int option) => Update(id, quiz => quiz with
    {
        Questions = quiz.Questions.Select((question, index) => index == questionIndex ? question with { ChosenOption = option } : question).ToList()
    });

    public void SetFollows(string id, string earlierId) => Update(id, quiz => quiz with { FollowsId = earlierId });

    public void Finish(string id) => Update(id, quiz => quiz with { FinishedAt = DateTimeOffset.Now });

    public void SetPracticeMaterial(string id, string material)
    {
        // A mistyped id means the quiz they are looking at.
        id = Find(id)?.Id ?? OpenQuizId ?? id;
        Update(id, quiz => quiz with { PracticeMaterial = material });
        if (Find(id) is { } quiz)
        {
            PracticeMade?.Invoke(quiz);
        }
    }

    public void Remove(string id) => Change(current => current.Where(quiz => quiz.Id != id).ToList());

    public void Clear() => Change(_ => []);

    // Everything about the quiz in question, and only the scores of the ones before it.
    public string Describe()
    {
        IReadOnlyList<Quiz> all = Quizzes;
        Quiz? main = all.FirstOrDefault(quiz => quiz.Id == OpenQuizId) ?? all.LastOrDefault();
        if (main is null)
        {
            return "";
        }

        StringBuilder description = new();
        foreach (Quiz quiz in all.Where(quiz => quiz != main).TakeLast(4))
        {
            description.AppendLine($"- {DescribeHeading(quiz)}");
        }
        description.AppendLine($"- {DescribeHeading(main)}{(main.Id == OpenQuizId ? " They have this one open." : "")}");
        if (main.Source.Length > 0)
        {
            description.AppendLine($"  Made from: {main.Source}");
        }

        if (!main.IsFinished)
        {
            if (main.Id == OpenQuizId && OpenQuestionIndex is int index && index < main.Questions.Count)
            {
                QuizQuestion question = main.Questions[index];
                description.AppendLine($"  On the screen now, question {index + 1}: {question.Question} Options: {string.Join(" / ", question.Options)}");
            }
            return description.ToString();
        }

        description.AppendLine($"  By topic: {string.Join("; ", main.Topics.Select(topic => $"{topic.Name} {topic.CorrectCount} of {topic.QuestionCount}"))}");
        foreach (QuizQuestion question in main.Questions)
        {
            description.AppendLine(question.IsCorrect
                ? $"  Right: {question.Question}"
                : $"  Wrong ({question.Topic}): {question.Question} They chose: {question.ChosenText}. Right answer: {question.CorrectText}.");
        }
        if (main.PracticeMaterial.Length > 0)
        {
            description.AppendLine("  They have practice material for it.");
        }
        return description.ToString();
    }

    private static string DescribeHeading(Quiz quiz) =>
        $"{quiz.Id} \"{quiz.Title}\" ({quiz.MadeAt.LocalDateTime:d MMMM}): "
        + (quiz.IsFinished ? $"{quiz.CorrectCount} of {quiz.Questions.Count} right." : $"not finished, {quiz.AnsweredCount} of {quiz.Questions.Count} answered.")
        + (quiz.FollowsId is null ? "" : $" Follow-up to {quiz.FollowsId}.");

    private void Update(string id, Func<Quiz, Quiz> update) => Change(current => current.Select(quiz => quiz.Id == id ? update(quiz) : quiz).ToList());

    private void Change(Func<List<Quiz>, List<Quiz>> change)
    {
        lock (quizzesLock)
        {
            quizzes = change(quizzes);
            file.Save(quizzes);
        }
        Changed?.Invoke();
    }
}
