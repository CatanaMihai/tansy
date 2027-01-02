using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Tansy.Windows.Core;
using Tansy.Windows.Models.Progress;
using Tansy.Windows.Services.Progress;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Tansy.Windows.Views;

// Makes quizzes, lets the user click through them, and goes from the results to practice and a
// follow-up quiz. Tansy writes the questions and the material; this screen keeps the score.
public partial class QuizView : System.Windows.Controls.UserControl
{
    private AssistantProgress? progress;
    private ConversationOrchestrator? conversationOrchestrator;
    private Action? showScreen;
    private string? openQuizId;
    private int questionIndex;
    private bool isWaiting;
    private bool wasStopped;

    private sealed record QuizRow(string Id, string Title, string Details, string ActionLabel);

    private sealed record TopicRow(string Name, string ScoreLabel, GridLength RightWidth, GridLength WrongWidth);

    public QuizView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => RememberWhatIsOpen();
    }

    public void Initialize(AssistantProgress initializedProgress, ConversationOrchestrator initializedConversationOrchestrator, Action initializedShowScreen)
    {
        conversationOrchestrator = initializedConversationOrchestrator;
        Initialize(initializedProgress, initializedShowScreen, initializedConversationOrchestrator.CanMakeQuizzes);
    }

    private void Initialize(AssistantProgress initializedProgress, Action initializedShowScreen, bool canMakeQuizzes)
    {
        progress = initializedProgress;
        showScreen = initializedShowScreen;
        MakeCard.Visibility = canMakeQuizzes ? Visibility.Visible : Visibility.Collapsed;
        NeedsSubscriptionText.Visibility = canMakeQuizzes ? Visibility.Collapsed : Visibility.Visible;

        // Tansy answers on another thread. Quizzes also arrive when they are asked for by voice.
        progress.Quizzes.QuizMade += quiz => Dispatcher.BeginInvoke(() => ShowArrival(quiz.Id, Open));
        progress.Quizzes.PracticeMade += quiz => Dispatcher.BeginInvoke(() => ShowArrival(quiz.Id, ShowPractice));
        progress.Quizzes.Changed += () => Dispatcher.BeginInvoke(RefreshList);
        ShowList();
    }

    private Quiz? OpenQuiz => progress?.Quizzes.Find(openQuizId);

    private void ShowArrival(string quizId, Action<string> show)
    {
        HideStatus();
        show(quizId);
        showScreen?.Invoke();
    }

    private void Open(string quizId)
    {
        openQuizId = quizId;
        if (OpenQuiz is not { } quiz)
        {
            ShowList();
        }
        else if (quiz.IsFinished)
        {
            ShowResults(quizId);
        }
        else
        {
            int firstUnanswered = quiz.Questions.ToList().FindIndex(question => !question.IsAnswered);
            ShowQuestion(firstUnanswered < 0 ? quiz.Questions.Count - 1 : firstUnanswered);
        }
    }

    private void ShowPage(FrameworkElement page, string title)
    {
        foreach (FrameworkElement other in new FrameworkElement[] { ListPage, QuestionPage, ResultsPage, PracticePage })
        {
            other.Visibility = other == page ? Visibility.Visible : Visibility.Collapsed;
        }
        PageTitle.Text = title;
        BackButton.Visibility = page == ListPage ? Visibility.Collapsed : Visibility.Visible;
        if (!isWaiting)
        {
            HideStatus();
        }
        RememberWhatIsOpen();
    }

    private void RememberWhatIsOpen()
    {
        if (progress is not null)
        {
            progress.Quizzes.OpenQuizId = IsVisible ? openQuizId : null;
            progress.Quizzes.OpenQuestionIndex = IsVisible && QuestionPage.Visibility == Visibility.Visible ? questionIndex : null;
        }
    }

    // ── All quizzes ───────────────────────────────────────────────────

    private void ShowList()
    {
        openQuizId = null;
        RefreshList();
        ShowPage(ListPage, "Quizzes");
    }

    private void RefreshList()
    {
        IReadOnlyList<Quiz> quizzes = progress?.Quizzes.Quizzes ?? [];
        QuizRows.ItemsSource = quizzes.Reverse().Select(quiz => new QuizRow(quiz.Id, quiz.Title, DescribeRow(quiz), quiz switch
        {
            { IsFinished: true } => "Results",
            { AnsweredCount: > 0 } => "Continue",
            _ => "Start"
        })).ToList();
        EarlierHeader.Visibility = quizzes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // It may have been removed by "Forget everything" while it was open.
        if (openQuizId is not null && OpenQuiz is null)
        {
            ShowList();
        }
    }

    private string DescribeRow(Quiz quiz)
    {
        string score = quiz.IsFinished
            ? $"{quiz.CorrectCount} of {quiz.Questions.Count} right"
            : $"{quiz.AnsweredCount} of {quiz.Questions.Count} answered";
        string before = progress?.Quizzes.Find(quiz.FollowsId) is { IsFinished: true } earlier
            ? $" · follow-up, {earlier.CorrectCount} of {earlier.Questions.Count} before"
            : "";
        return $"{quiz.MadeAt.LocalDateTime:d MMM} · {score}{before}";
    }

    private async void SubjectField_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await MakeQuizAsync();
        }
    }

    private async void MakeButton_Click(object sender, RoutedEventArgs e) => await MakeQuizAsync();

    private async Task MakeQuizAsync()
    {
        string subject = SubjectField.Text.Trim();
        if (subject.Length == 0)
        {
            SubjectField.Focus();
            return;
        }

        string length = LengthChoices.Children.OfType<RadioButton>().First(choice => choice.IsChecked == true).Tag.ToString()!;
        if (await AskAsync($"Make me a quiz with {length} questions about: {subject}", "Making your quiz. Reading a whole lecture can take a minute.") is not null)
        {
            SubjectField.Text = "";
        }
    }

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QuizRow row })
        {
            Open(row.Id);
        }
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QuizRow row })
        {
            progress?.Quizzes.Remove(row.Id);
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => ShowList();

    // ── Answering ─────────────────────────────────────────────────────

    private void ShowQuestion(int index)
    {
        if (OpenQuiz is not { } quiz)
        {
            return;
        }

        questionIndex = index;
        QuizQuestion question = quiz.Questions[index];
        QuestionNumber.Text = $"Question {index + 1} of {quiz.Questions.Count}";
        Typeset.SetText(QuestionText, question.Question);

        OptionList.Children.Clear();
        for (int option = 0; option < question.Options.Count; option += 1)
        {
            OptionList.Children.Add(CreateOption(option, ((char)('A' + option)).ToString(), question.Options[option], question.ChosenOption));
        }
        // Guessing right would hide something that needs practice.
        OptionList.Children.Add(CreateOption(QuizQuestion.DoNotKnow, "?", "I don't know", question.ChosenOption));

        QuestionScroller.ScrollToTop();
        ShowPage(QuestionPage, quiz.Title);
        UpdateProgress(quiz);
    }

    private RadioButton CreateOption(int option, string letter, string text, int? chosenOption)
    {
        TextBlock label = new() { TextWrapping = TextWrapping.Wrap };
        label.SetResourceReference(StyleProperty, "Body");
        label.FontSize = 15;
        Typeset.SetText(label, text);
        RadioButton button = new()
        {
            Style = (Style)Resources["AnswerOption"],
            GroupName = "QuizAnswer",
            Tag = letter,
            Content = label,
            IsChecked = chosenOption == option
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{letter}. {text}");
        button.Checked += (_, _) => Choose(option);
        return button;
    }

    private void Choose(int option)
    {
        if (openQuizId is null)
        {
            return;
        }
        progress?.Quizzes.Answer(openQuizId, questionIndex, option);
        if (OpenQuiz is { } quiz)
        {
            UpdateProgress(quiz);
        }
    }

    private void UpdateProgress(Quiz quiz)
    {
        ProgressDots.Children.Clear();
        for (int index = 0; index < quiz.Questions.Count; index += 1)
        {
            Border dot = new() { Width = index == questionIndex ? 26 : 14, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 5, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, quiz.Questions[index].IsAnswered || index == questionIndex ? "Accent" : "ControlFillPressed");
            dot.Opacity = quiz.Questions[index].IsAnswered && index != questionIndex ? 0.55 : 1;
            ProgressDots.Children.Add(dot);
        }

        bool isLast = questionIndex == quiz.Questions.Count - 1;
        int unansweredCount = quiz.Questions.Count - quiz.AnsweredCount;
        NextButton.Content = isLast ? "See results" : "Next";
        NextButton.IsEnabled = !isLast || unansweredCount == 0;
        PreviousButton.Visibility = questionIndex > 0 ? Visibility.Visible : Visibility.Hidden;
        UnansweredText.Text = isLast && unansweredCount > 0
            ? $"{unansweredCount} {(unansweredCount == 1 ? "question" : "questions")} left to answer"
            : "";
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e) => ShowQuestion(Math.Max(questionIndex - 1, 0));

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (OpenQuiz is not { } quiz)
        {
            return;
        }

        if (questionIndex < quiz.Questions.Count - 1)
        {
            ShowQuestion(questionIndex + 1);
            return;
        }
        progress?.FinishQuiz(quiz.Id);
        ShowResults(quiz.Id);
    }

    // ── Results ───────────────────────────────────────────────────────

    private void ResultsButton_Click(object sender, RoutedEventArgs e)
    {
        if (openQuizId is not null)
        {
            ShowResults(openQuizId);
        }
    }

    private void ShowResults(string quizId)
    {
        openQuizId = quizId;
        if (OpenQuiz is not { } quiz)
        {
            return;
        }

        Quiz? earlier = progress?.Quizzes.Find(quiz.FollowsId) is { IsFinished: true } followed ? followed : null;
        bool hasMistakes = quiz.CorrectCount < quiz.Questions.Count;
        ScoreText.Text = $"{quiz.CorrectCount} of {quiz.Questions.Count} right";
        ComparisonText.Text = DescribeComparison(quiz, earlier);
        TopicRows.ItemsSource = quiz.Topics.Select(topic => CreateTopicRow(topic, earlier)).ToList();
        // What to learn from comes first.
        AnswerRows.ItemsSource = quiz.Questions.OrderBy(question => question.IsCorrect).ToList();

        PracticeButton.Visibility = hasMistakes || quiz.PracticeMaterial.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PracticeButton.Content = quiz.PracticeMaterial.Length > 0 ? "Open practice" : "Practise what I missed";
        FollowUpButton.Content = hasMistakes ? "Quiz me again" : "Try a harder quiz";
        ResultsPage.ScrollToTop();
        ShowPage(ResultsPage, quiz.Title);
    }

    private static string DescribeComparison(Quiz quiz, Quiz? earlier)
    {
        string[] weakTopics = quiz.Topics.Where(topic => topic.CorrectCount < topic.QuestionCount).Select(topic => topic.Name).ToArray();
        string advice = weakTopics.Length == 0
            ? "You got everything right."
            : $"To practise: {string.Join(", ", weakTopics)}.";
        if (earlier is null)
        {
            return advice;
        }

        // The two quizzes can have different numbers of questions.
        int percentBefore = GetPercent(earlier);
        int percentNow = GetPercent(quiz);
        string change = percentNow > percentBefore ? $"Up from {percentBefore}% to {percentNow}%."
            : percentNow < percentBefore ? $"Down from {percentBefore}% to {percentNow}%."
            : $"The same as last time, {percentNow}%.";
        return $"{change} {advice}";
    }

    private static int GetPercent(Quiz quiz) => (int)Math.Round(100.0 * quiz.CorrectCount / quiz.Questions.Count);

    private static TopicRow CreateTopicRow(TopicResult topic, Quiz? earlier)
    {
        TopicResult? before = earlier?.Topics.FirstOrDefault(other => string.Equals(other.Name, topic.Name, StringComparison.OrdinalIgnoreCase));
        string label = $"{topic.CorrectCount} of {topic.QuestionCount}"
            + (before is null ? "" : $" · {before.CorrectCount} of {before.QuestionCount} before");
        return new TopicRow(
            topic.Name,
            label,
            new GridLength(topic.CorrectCount, GridUnitType.Star),
            new GridLength(topic.QuestionCount - topic.CorrectCount, GridUnitType.Star));
    }

    // ── Practice and the next quiz ────────────────────────────────────

    private async void PracticeButton_Click(object sender, RoutedEventArgs e)
    {
        if (OpenQuiz is not { } quiz)
        {
            return;
        }

        if (quiz.PracticeMaterial.Length > 0)
        {
            ShowPractice(quiz.Id);
            return;
        }
        await AskAsync($"Write me practice material for what I got wrong in quiz {quiz.Id}, \"{quiz.Title}\"", "Writing your practice material. This can take a minute.");
    }

    private void ShowPractice(string quizId)
    {
        openQuizId = quizId;
        if (OpenQuiz is { } quiz)
        {
            PracticeReader.NoteContent = quiz.PracticeMaterial;
            ShowPage(PracticePage, $"Practice: {quiz.Title}");
        }
    }

    private async void FollowUpButton_Click(object sender, RoutedEventArgs e)
    {
        if (OpenQuiz is not { } quiz)
        {
            return;
        }

        string request = quiz.CorrectCount < quiz.Questions.Count
            ? $"Make me a follow-up quiz to {quiz.Id}, \"{quiz.Title}\", with new questions, to see whether I have improved"
            : $"Make me a harder follow-up quiz to {quiz.Id}, \"{quiz.Title}\", with new questions";
        if (await AskAsync(request, "Making your next quiz. This can take a minute.") is { } followUp)
        {
            progress?.Quizzes.SetFollows(followUp.Id, quiz.Id);
        }
    }

    // ── Waiting for Tansy ─────────────────────────────────────────────

    // The quiz that was made or got practice material, or null. Its own event has shown it by then.
    private async Task<Quiz?> AskAsync(string request, string waitingText)
    {
        if (conversationOrchestrator is null || progress is null || isWaiting)
        {
            return null;
        }

        Quiz? arrived = null;
        void NoteArrival(Quiz quiz) => arrived = quiz;
        wasStopped = false;
        progress.Quizzes.QuizMade += NoteArrival;
        progress.Quizzes.PracticeMade += NoteArrival;
        ShowWaiting(waitingText);
        try
        {
            string answer = await conversationOrchestrator.AskAndWaitAsync(request);
            if (arrived is null && wasStopped)
            {
                HideStatus();
            }
            else if (arrived is null)
            {
                ShowStatus(answer.Length > 0 ? answer : "That didn't work. Please try again.");
            }
        }
        finally
        {
            progress.Quizzes.QuizMade -= NoteArrival;
            progress.Quizzes.PracticeMade -= NoteArrival;
            SetWaiting(false);
        }
        return arrived;
    }

    private void ShowWaiting(string text)
    {
        ShowStatus(text);
        SetWaiting(true);
    }

    private void SetWaiting(bool isNowWaiting)
    {
        isWaiting = isNowWaiting;
        WorkingBar.Visibility = StopButton.Visibility = isNowWaiting ? Visibility.Visible : Visibility.Collapsed;
        MakeButton.IsEnabled = PracticeButton.IsEnabled = FollowUpButton.IsEnabled = ReadyButton.IsEnabled = !isNowWaiting;
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusBar.Visibility = Visibility.Visible;
    }

    private void HideStatus() => StatusBar.Visibility = Visibility.Collapsed;

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        wasStopped = true;
        if (conversationOrchestrator is not null)
        {
            await conversationOrchestrator.SubmitTypedInputAsync("stop");
        }
    }
}
