using System.Windows;
using System.Windows.Controls;
using Clicky.Windows.Services.Notes;

namespace Clicky.Windows.Views;

// Shows one note as a typeset page the user can scroll, select and copy from.
public sealed class NoteReader : FlowDocumentScrollViewer
{
    private const double WidestTextColumn = 680;

    public static readonly DependencyProperty NoteContentProperty = DependencyProperty.Register(
        nameof(NoteContent), typeof(string), typeof(NoteReader), new PropertyMetadata("", (reader, _) => ((NoteReader)reader).Rebuild()));

    public static readonly DependencyProperty TextScaleProperty = DependencyProperty.Register(
        nameof(TextScale), typeof(double), typeof(NoteReader), new PropertyMetadata(1.0, (reader, _) => ((NoteReader)reader).Rebuild()));

    public string NoteContent { get => (string)GetValue(NoteContentProperty); set => SetValue(NoteContentProperty, value); }
    public double TextScale { get => (double)GetValue(TextScaleProperty); set => SetValue(TextScaleProperty, value); }

    // The narrowest space left on each side of the text.
    public double SideMargin { get; set; } = 32;

    public NoteReader()
    {
        IsToolBarVisible = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        SetResourceReference(SelectionBrushProperty, "TextSelection");
        SizeChanged += (_, _) => FitMargins();
    }

    private void Rebuild()
    {
        Document = new NoteDocumentBuilder(TextScale).Build(NoteMarkup.Parse(NoteContent ?? ""));
        FitMargins();
    }

    // Long lines are hard to follow, so extra width becomes margin.
    private void FitMargins()
    {
        if (Document is not null && ActualWidth > 0)
        {
            double side = Math.Max(SideMargin, (ActualWidth - WidestTextColumn * TextScale) / 2);
            Document.PagePadding = new Thickness(side, 6, side, 36);
        }
    }
}
