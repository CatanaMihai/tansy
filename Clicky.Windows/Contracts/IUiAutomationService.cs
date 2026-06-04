using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IUiAutomationService : IUiElementResolver
{
    WindowUiSummary? CaptureWindowSummary(WindowInfo windowInfo, int maxElements = 14);
    BrowserPageSnapshot? CaptureBrowserPageSnapshot(WindowInfo windowInfo);
    UiActionResult InvokeElement(WindowInfo windowInfo, UiElementLocator locator);
    UiActionResult FocusElement(WindowInfo windowInfo, UiElementLocator locator);
    UiActionResult SetElementText(WindowInfo windowInfo, UiElementLocator locator, string text);
    bool TryFillSaveAsDialog(string fileName);
}
