using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IUiElementResolver
{
    UiElementInfo? ResolveElement(WindowInfo windowInfo, UiElementLocator locator);
}
