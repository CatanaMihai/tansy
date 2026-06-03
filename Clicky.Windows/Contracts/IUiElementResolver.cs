using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IUiElementResolver
{
    UiElementInfo? ResolveElement(WindowInfo windowInfo, UiElementLocator locator);
}
