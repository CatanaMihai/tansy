using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
namespace Clicky.Windows.Services.Overlay;

public sealed class OverlayWindowViewModel : INotifyPropertyChanged
{
    private OverlayVisualState visualState = OverlayVisualState.Hidden;
    private string responseText = "";
    private double pointerLeft = 120;
    private double pointerTop = 120;
    private double bubbleLeft = 166;
    private double bubbleTop = 82;
    private Visibility pointerVisibility = Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    // Whether the companion pointer is rendered in THIS monitor's overlay window.
    // Only the window whose monitor currently contains the companion shows it.
    public Visibility PointerVisibility
    {
        get => pointerVisibility;
        set
        {
            pointerVisibility = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BubbleVisibility));
        }
    }

    public Visibility BubbleVisibility =>
        pointerVisibility == Visibility.Visible && !string.IsNullOrWhiteSpace(ResponseText)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public OverlayVisualState VisualState
    {
        get => visualState;
        set
        {
            visualState = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(OrbSize));
            OnPropertyChanged(nameof(OrbVisibility));
            OnPropertyChanged(nameof(RingVisibility));
        }
    }

    public string ResponseText
    {
        get => responseText;
        set
        {
            responseText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BubbleVisibility));
        }
    }

    public double PointerLeft
    {
        get => pointerLeft;
        set
        {
            pointerLeft = value;
            OnPropertyChanged();
        }
    }

    public double PointerTop
    {
        get => pointerTop;
        set
        {
            pointerTop = value;
            OnPropertyChanged();
        }
    }

    public double BubbleLeft
    {
        get => bubbleLeft;
        set
        {
            bubbleLeft = value;
            OnPropertyChanged();
        }
    }

    public double BubbleTop
    {
        get => bubbleTop;
        set
        {
            bubbleTop = value;
            OnPropertyChanged();
        }
    }

    // Out of the way at rest, and larger once there is something to show.
    public double OrbSize => VisualState == OverlayVisualState.Standby ? 16 : 40;
    public Visibility RingVisibility => VisualState == OverlayVisualState.Pointing ? Visibility.Visible : Visibility.Collapsed;
    public Visibility OrbVisibility => VisualState == OverlayVisualState.Pointing ? Visibility.Collapsed : Visibility.Visible;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
