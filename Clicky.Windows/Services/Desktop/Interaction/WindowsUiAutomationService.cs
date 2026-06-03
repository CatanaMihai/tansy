using System.Windows.Automation;
using System.Globalization;
using System.Text;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop.Interaction;

public sealed class WindowsUiAutomationService : IUiAutomationService
{
    public WindowUiSummary? CaptureWindowSummary(WindowInfo windowInfo, int maxElements = 14)
    {
        try
        {
            AutomationElement rootElement = AutomationElement.FromHandle(windowInfo.Handle);
            List<UiElementInfo> actionableElements = [];
            List<string> ribbonOrToolbarSummary = [];
            bool hasEditableDocumentSurface = false;
            bool hasAddressBar = false;
            bool hasNewTabControl = false;
            bool hasBlankDocumentControl = false;

            AutomationElementCollection descendants = rootElement.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            foreach (AutomationElement element in descendants.Cast<AutomationElement>())
            {
                string name = SafeGetName(element);
                string controlType = SafeGetControlTypeName(element);
                string automationId = SafeGetAutomationId(element);

                if (!hasEditableDocumentSurface
                    && (string.Equals(controlType, "Document", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(controlType, "Edit", StringComparison.OrdinalIgnoreCase)))
                {
                    hasEditableDocumentSurface = true;
                }

                if (!hasAddressBar
                    && (name.Contains("address", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("search or enter web address", StringComparison.OrdinalIgnoreCase)
                        || automationId.Contains("address", StringComparison.OrdinalIgnoreCase)))
                {
                    hasAddressBar = true;
                }

                if (!hasNewTabControl && name.Contains("new tab", StringComparison.OrdinalIgnoreCase))
                {
                    hasNewTabControl = true;
                }

                if (!hasBlankDocumentControl && name.Contains("blank document", StringComparison.OrdinalIgnoreCase))
                {
                    hasBlankDocumentControl = true;
                }

                if (string.Equals(controlType, "TabItem", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(name)
                    && ribbonOrToolbarSummary.Count < 8
                    && !ribbonOrToolbarSummary.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    ribbonOrToolbarSummary.Add(name);
                }

                if (actionableElements.Count >= maxElements || !IsActionableControl(controlType))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(automationId))
                {
                    continue;
                }

                actionableElements.Add(ToUiElementInfo(element));
            }

            List<string> knownWorkflowStates = [];
            if (windowInfo.ProcessName.Contains("WINWORD", StringComparison.OrdinalIgnoreCase)
                || windowInfo.Title.Contains("Word", StringComparison.OrdinalIgnoreCase))
            {
                if (hasBlankDocumentControl)
                {
                    knownWorkflowStates.Add("word_start_screen");
                }

                if (hasEditableDocumentSurface)
                {
                    knownWorkflowStates.Add("word_document_surface_present");
                }
            }

            if (hasAddressBar)
            {
                knownWorkflowStates.Add("browser_navigation_ready");
            }

            if (hasEditableDocumentSurface)
            {
                knownWorkflowStates.Add("editable_text_surface_present");
            }

            return new WindowUiSummary
            {
                AppName = windowInfo.ProcessName,
                WindowTitle = windowInfo.Title,
                HasEditableDocumentSurface = hasEditableDocumentSurface,
                HasAddressBar = hasAddressBar,
                HasNewTabControl = hasNewTabControl,
                HasBlankDocumentControl = hasBlankDocumentControl,
                TopLevelActionableElements = actionableElements,
                RibbonOrToolbarSummary = ribbonOrToolbarSummary,
                KnownWorkflowStates = knownWorkflowStates
            };
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowsUiAutomationService.CaptureWindowSummary", exception);
            return null;
        }
    }

    public UiElementInfo? ResolveElement(WindowInfo windowInfo, UiElementLocator locator)
    {
        try
        {
            AutomationElement rootElement = AutomationElement.FromHandle(windowInfo.Handle);
            AutomationElement? matchedElement = FindMatchingElement(rootElement, locator);
            return matchedElement is null ? null : ToUiElementInfo(matchedElement);
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowsUiAutomationService.ResolveElement", exception);
            return null;
        }
    }

    public UiActionResult InvokeElement(WindowInfo windowInfo, UiElementLocator locator)
    {
        return ExecuteAgainstElement(windowInfo, locator, "invoke_element", element =>
        {
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out object? invokePatternObject)
                && invokePatternObject is InvokePattern invokePattern)
            {
                invokePattern.Invoke();
                return true;
            }

            if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectionItemPatternObject)
                && selectionItemPatternObject is SelectionItemPattern selectionItemPattern)
            {
                selectionItemPattern.Select();
                return true;
            }

            if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? expandCollapsePatternObject)
                && expandCollapsePatternObject is ExpandCollapsePattern expandCollapsePattern)
            {
                if (expandCollapsePattern.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
                {
                    expandCollapsePattern.Expand();
                }
                else
                {
                    expandCollapsePattern.Collapse();
                }

                return true;
            }

            if (element.Current.IsEnabled)
            {
                element.SetFocus();
                return true;
            }

            return false;
        });
    }

    public UiActionResult FocusElement(WindowInfo windowInfo, UiElementLocator locator)
    {
        return ExecuteAgainstElement(windowInfo, locator, "focus_element", element =>
        {
            element.SetFocus();
            return true;
        });
    }

    public UiActionResult SetElementText(WindowInfo windowInfo, UiElementLocator locator, string text)
    {
        return ExecuteAgainstElement(windowInfo, locator, "set_text_value", element =>
        {
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object? valuePatternObject)
                && valuePatternObject is ValuePattern valuePattern
                && !valuePattern.Current.IsReadOnly)
            {
                valuePattern.SetValue(text);
                return true;
            }

            return false;
        });
    }

    private static UiActionResult ExecuteAgainstElement(
        WindowInfo windowInfo,
        UiElementLocator locator,
        string actionName,
        Func<AutomationElement, bool> action)
    {
        try
        {
            AutomationElement rootElement = AutomationElement.FromHandle(windowInfo.Handle);
            AutomationElement? matchedElement = FindMatchingElement(rootElement, locator);
            if (matchedElement is null)
            {
                return new UiActionResult
                {
                    WasSuccessful = false,
                    Message = $"no ui element matched {DescribeLocator(locator)}.",
                    VerificationHint = $"missing element for {actionName}"
                };
            }

            bool wasSuccessful = action(matchedElement);
            UiElementInfo matchedElementInfo = ToUiElementInfo(matchedElement);
            return new UiActionResult
            {
                WasSuccessful = wasSuccessful,
                Message = wasSuccessful
                    ? $"{actionName.Replace('_', ' ')} succeeded on {matchedElementInfo.Name}."
                    : $"{actionName.Replace('_', ' ')} could not be performed on {matchedElementInfo.Name}.",
                VerificationHint = matchedElementInfo.Name,
                MatchedElement = matchedElementInfo
            };
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException($"WindowsUiAutomationService.{actionName}", exception);
            return new UiActionResult
            {
                WasSuccessful = false,
                Message = exception.Message,
                VerificationHint = actionName
            };
        }
    }

    private static AutomationElement? FindMatchingElement(AutomationElement rootElement, UiElementLocator locator)
    {
        AutomationElementCollection descendants = rootElement.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        foreach (AutomationElement element in descendants.Cast<AutomationElement>())
        {
            if (IsLocatorMatch(element, locator))
            {
                return element;
            }
        }

        return null;
    }

    private static bool IsLocatorMatch(AutomationElement element, UiElementLocator locator)
    {
        string name = SafeGetName(element);
        string automationId = SafeGetAutomationId(element);
        string controlType = SafeGetControlTypeName(element);

        bool automationIdMatches = string.IsNullOrWhiteSpace(locator.AutomationId)
            || string.Equals(automationId, locator.AutomationId, StringComparison.OrdinalIgnoreCase);

        bool controlTypeMatches = string.IsNullOrWhiteSpace(locator.ControlType)
            || string.Equals(controlType, locator.ControlType, StringComparison.OrdinalIgnoreCase);

        bool nameMatches = string.IsNullOrWhiteSpace(locator.ElementName)
            || string.Equals(name, locator.ElementName, StringComparison.OrdinalIgnoreCase)
            || (locator.AllowPartialNameMatch
                && (name.Contains(locator.ElementName, StringComparison.OrdinalIgnoreCase)
                    || NormalizeForMatch(name).Contains(NormalizeForMatch(locator.ElementName), StringComparison.OrdinalIgnoreCase)));

        return automationIdMatches && controlTypeMatches && nameMatches;
    }

    private static UiElementInfo ToUiElementInfo(AutomationElement element)
    {
        string parentName = "";
        try
        {
            AutomationElement? parentElement = TreeWalker.ControlViewWalker.GetParent(element);
            parentName = parentElement?.Current.Name ?? "";
        }
        catch
        {
            parentName = "";
        }

        return new UiElementInfo
        {
            Name = SafeGetName(element),
            ControlType = SafeGetControlTypeName(element),
            AutomationId = SafeGetAutomationId(element),
            IsEnabled = element.Current.IsEnabled,
            IsOffscreen = element.Current.IsOffscreen,
            ShortcutHint = element.Current.AcceleratorKey ?? "",
            ParentName = parentName,
            BoundsLeft = element.Current.BoundingRectangle.Left,
            BoundsTop = element.Current.BoundingRectangle.Top,
            BoundsWidth = element.Current.BoundingRectangle.Width,
            BoundsHeight = element.Current.BoundingRectangle.Height
        };
    }

    private static bool IsActionableControl(string controlType)
    {
        return controlType is
            "Button"
            or "TabItem"
            or "MenuItem"
            or "Edit"
            or "Document"
            or "ListItem"
            or "Hyperlink"
            or "ComboBox"
            or "Custom";
    }

    private static string SafeGetName(AutomationElement element)
    {
        try
        {
            return element.Current.Name ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string SafeGetAutomationId(AutomationElement element)
    {
        try
        {
            return element.Current.AutomationId ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string SafeGetControlTypeName(AutomationElement element)
    {
        try
        {
            return element.Current.ControlType.ProgrammaticName.Replace("ControlType.", "", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return "";
        }
    }

    private static string DescribeLocator(UiElementLocator locator)
    {
        if (!string.IsNullOrWhiteSpace(locator.ElementName))
        {
            return locator.ElementName;
        }

        if (!string.IsNullOrWhiteSpace(locator.AutomationId))
        {
            return locator.AutomationId;
        }

        return locator.ControlType;
    }

    private static string NormalizeForMatch(string text)
    {
        string normalized = text.Normalize(NormalizationForm.FormD);
        StringBuilder stringBuilder = new(normalized.Length);
        foreach (char character in normalized)
        {
            UnicodeCategory unicodeCategory = CharUnicodeInfo.GetUnicodeCategory(character);
            if (unicodeCategory == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character) || char.IsWhiteSpace(character))
            {
                stringBuilder.Append(char.ToLowerInvariant(character));
            }
        }

        return stringBuilder.ToString().Normalize(NormalizationForm.FormC);
    }
}
