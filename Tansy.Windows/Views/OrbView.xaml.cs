using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Tansy.Windows.Services.Overlay;

namespace Tansy.Windows.Views;

// Tansy's face: a golden flower with a pointer at rest, sound bars while it listens or talks, a spinner while it works.
public partial class OrbView : System.Windows.Controls.UserControl
{
    private static readonly SolidColorBrush Gold = new(System.Windows.Media.Color.FromRgb(0xFF, 0xBE, 0x2E));

    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(OverlayVisualState), typeof(OrbView),
        new PropertyMetadata(OverlayVisualState.Standby, (orb, _) => ((OrbView)orb).ShowState()));

    public OverlayVisualState State { get => (OverlayVisualState)GetValue(StateProperty); set => SetValue(StateProperty, value); }

    public OrbView()
    {
        InitializeComponent();
        // Nothing animates while the orb is out of sight.
        IsVisibleChanged += (_, _) => ShowState();
    }

    private void ShowState()
    {
        bool isWorking = State is OverlayVisualState.Processing or OverlayVisualState.Executing;
        bool hasSound = State is OverlayVisualState.Listening or OverlayVisualState.Responding;
        Spinner.Visibility = isWorking ? Visibility.Visible : Visibility.Collapsed;
        Bars.Visibility = hasSound ? Visibility.Visible : Visibility.Collapsed;
        Arrow.Visibility = isWorking || hasSound ? Visibility.Collapsed : Visibility.Visible;
        if (State == OverlayVisualState.Hidden)
        {
            Petals.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SwitchOff");
        }
        else
        {
            Petals.Fill = Gold;
        }

        bool canAnimate = IsVisible && SystemParameters.ClientAreaAnimation;
        SpinnerTurn.BeginAnimation(RotateTransform.AngleProperty, isWorking && canAnimate
            ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever }
            : null);

        double beat = State == OverlayVisualState.Listening ? 0.32 : 0.5;
        for (int index = 0; index < Bars.Children.Count; index += 1)
        {
            ((ScaleTransform)Bars.Children[index].RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, hasSound && canAnimate
                ? new DoubleAnimation(1, 0.4, TimeSpan.FromSeconds(beat + index * 0.07))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                }
                : null);
        }
    }
}
