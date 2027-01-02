using System.Windows;
using System.Windows.Controls;

namespace Tansy.Windows.Views;

// Shows bold words, code and formulas in an ordinary TextBlock: views:Typeset.Text="...".
public static class Typeset
{
    private const double NoteTextSize = 15;

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(Typeset), new PropertyMetadata("", (target, change) =>
        {
            if (target is TextBlock textBlock)
            {
                textBlock.Inlines.Clear();
                new NoteDocumentBuilder(textBlock.FontSize / NoteTextSize).AddText(textBlock.Inlines, change.NewValue as string ?? "");
            }
        }));

    public static string GetText(DependencyObject target) => (string)target.GetValue(TextProperty);
    public static void SetText(DependencyObject target, string value) => target.SetValue(TextProperty, value);
}
