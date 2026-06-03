using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IUiAutomationService : IUiElementResolver
{
    WindowUiSummary? CaptureWindowSummary(WindowInfo windowInfo, int maxElements = 14);
    UiActionResult InvokeElement(WindowInfo windowInfo, UiElementLocator locator);
    UiActionResult FocusElement(WindowInfo windowInfo, UiElementLocator locator);
    UiActionResult SetElementText(WindowInfo windowInfo, UiElementLocator locator, string text);
}
