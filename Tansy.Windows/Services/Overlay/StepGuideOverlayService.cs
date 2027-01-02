using Tansy.Windows.Core;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Services.Progress;

namespace Tansy.Windows.Services.Overlay;

// Shows the open guide on screen and passes its buttons on to Tansy.
public sealed class StepGuideOverlayService
{
    private readonly StepGuideTracker guide;
    private readonly ConversationOrchestrator orchestrator;
    private StepGuideWindow? window;

    public StepGuideOverlayService(StepGuideTracker initializedGuide, ConversationOrchestrator initializedOrchestrator)
    {
        guide = initializedGuide;
        orchestrator = initializedOrchestrator;
        guide.Changed += () => System.Windows.Application.Current?.Dispatcher.InvokeAsync(ShowCurrentGuide);
        orchestrator.StateChanged += (_, _) => UpdateButtons();
    }

    private void ShowCurrentGuide()
    {
        if (guide.Current is not { } current)
        {
            window?.Hide();
            return;
        }

        window ??= new StepGuideWindow(Ask, guide.Close);
        window.ShowGuide(current);
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (window is { IsVisible: true })
        {
            window.CanAsk = orchestrator.VoiceState is CompanionVoiceState.Idle or CompanionVoiceState.Responding or CompanionVoiceState.Error;
        }
    }

    private async void Ask(string words)
    {
        try
        {
            await orchestrator.InterruptAndAskAsync(words);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("StepGuideOverlayService.Ask", exception);
        }
    }
}
