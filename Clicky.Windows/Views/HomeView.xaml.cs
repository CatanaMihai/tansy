using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Clicky.Windows.Core;
using Clicky.Windows.ViewModels;

namespace Clicky.Windows.Views;

public partial class HomeView : System.Windows.Controls.UserControl
{
    private MainWindowViewModel? viewModel;
    private ConversationOrchestrator? conversationOrchestrator;

    public HomeView() => InitializeComponent();

    public void Initialize(MainWindowViewModel initializedViewModel, ConversationOrchestrator initializedConversationOrchestrator)
    {
        viewModel = initializedViewModel;
        conversationOrchestrator = initializedConversationOrchestrator;
        viewModel.PropertyChanged += HandleViewModelChanged;
    }

    private void HandleViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Keep the newest words in view, unless the user has scrolled up to read something.
        if (e.PropertyName is nameof(MainWindowViewModel.IsConversationEmpty)
            && ConversationScroller.VerticalOffset >= ConversationScroller.ScrollableHeight - 40)
        {
            Dispatcher.InvokeAsync(ConversationScroller.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendAsync();

    private async void MessageField_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SendAsync();
        }
    }

    private async void SuggestionButton_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel is not null && sender is FrameworkElement { Tag: string suggestion })
        {
            viewModel.TypedInput = suggestion;
            await SendAsync();
        }
    }

    private async Task SendAsync()
    {
        if (viewModel is null)
        {
            return;
        }
        await viewModel.SubmitTypedInputAsync();
        MessageField.Focus();
    }

    // A bare "stop" cancels the current request without switching Clicky off.
    private async void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (conversationOrchestrator is not null)
        {
            await conversationOrchestrator.SubmitTypedInputAsync("stop");
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e) => conversationOrchestrator?.ConfirmPendingAction();

    private void DenyButton_Click(object sender, RoutedEventArgs e) => conversationOrchestrator?.DenyPendingAction();
}
