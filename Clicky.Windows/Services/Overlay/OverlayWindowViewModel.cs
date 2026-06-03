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
    private Visibility overlayVisibility = Visibility.Collapsed;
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
            OnPropertyChanged(nameof(IsListening));
            OnPropertyChanged(nameof(IsStandby));
            OnPropertyChanged(nameof(IsProcessing));
            OnPropertyChanged(nameof(IsResponding));
            OnPropertyChanged(nameof(IsPointing));
            OnPropertyChanged(nameof(IsExecuting));
            OnPropertyChanged(nameof(ListeningVisibility));
            OnPropertyChanged(nameof(StandbyVisibility));
            OnPropertyChanged(nameof(ProcessingVisibility));
            OnPropertyChanged(nameof(PointingVisibility));
            OnPropertyChanged(nameof(ExecutingVisibility));
            OnPropertyChanged(nameof(PointerBrush));
        }
    }

    public string ResponseText
    {
        get => responseText;
        set
        {
            responseText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ResponseVisibility));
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

    public Visibility OverlayVisibility
    {
        get => overlayVisibility;
        set
        {
            overlayVisibility = value;
            OnPropertyChanged();
        }
    }

    public Visibility ResponseVisibility => string.IsNullOrWhiteSpace(ResponseText) ? Visibility.Collapsed : Visibility.Visible;
    public bool IsListening => VisualState == OverlayVisualState.Listening;
    public bool IsStandby => VisualState == OverlayVisualState.Standby;
    public bool IsProcessing => VisualState == OverlayVisualState.Processing;
    public bool IsResponding => VisualState == OverlayVisualState.Responding;
    public bool IsPointing => VisualState == OverlayVisualState.Pointing;
    public bool IsExecuting => VisualState == OverlayVisualState.Executing;
    public Visibility StandbyVisibility => IsStandby ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ListeningVisibility => IsListening ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ProcessingVisibility => IsProcessing ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PointingVisibility => IsPointing ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ExecutingVisibility => IsExecuting ? Visibility.Visible : Visibility.Collapsed;

    public System.Windows.Media.Brush PointerBrush => VisualState switch
    {
        OverlayVisualState.Standby    => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 139, 253)),
        OverlayVisualState.Listening  => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(63,  185, 80)),
        OverlayVisualState.Processing => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(210, 153, 34)),
        OverlayVisualState.Responding => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56,  139, 253)),
        OverlayVisualState.Executing  => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(188, 140, 255)),
        OverlayVisualState.Pointing   => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(14,  165, 233)),
        _ => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 139, 253))
    };

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
