using System.Windows;
using System.Windows.Controls;
using Tansy.Windows.Core;
using Tansy.Windows.Models.Progress;
using Tansy.Windows.Services.Progress;

namespace Tansy.Windows.Views;

// What is waiting to be reviewed, and everything Tansy did on the computer.
public partial class ActivityView : System.Windows.Controls.UserControl
{
    private const int MaximumShownActions = 100;
    private AssistantProgress? progress;
    private ConversationOrchestrator? conversationOrchestrator;

    public ActivityView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => Refresh();
    }

    public void Initialize(AssistantProgress initializedProgress, ConversationOrchestrator initializedConversationOrchestrator)
    {
        progress = initializedProgress;
        conversationOrchestrator = initializedConversationOrchestrator;
        // Changes come from whichever thread Tansy is answering on.
        progress.Reviews.Changed += () => Dispatcher.BeginInvoke(Refresh);
        progress.Actions.Changed += () => Dispatcher.BeginInvoke(Refresh);
    }

    private void Refresh()
    {
        if (progress is null || !IsVisible)
        {
            return;
        }

        IReadOnlyList<ReviewItem> reviewItems = progress.Reviews.Items;
        IReadOnlyList<PastAction> actions = progress.Actions.Actions.Reverse().Take(MaximumShownActions).ToList();
        ReviewItems.ItemsSource = reviewItems;
        PastActions.ItemsSource = actions;
        NoReviewsText.Visibility = reviewItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoActionsText.Visibility = actions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Visibility = actions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RemoveReviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReviewItem item })
        {
            progress?.Reviews.Remove(item.Id);
        }
    }

    private async void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: PastAction action } button || conversationOrchestrator is null)
        {
            return;
        }

        button.IsEnabled = false;
        string? problem = await conversationOrchestrator.UndoPastActionAsync(action.Id);
        ProblemText.Text = problem ?? "";
        ProblemText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        button.IsEnabled = true;
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e) => progress?.Actions.Clear();
}
