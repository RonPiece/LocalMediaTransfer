using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using LocalMediaTransfer.GUI.AppServices;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace LocalMediaTransfer.GUI;

public sealed partial class MainWindow
{
    private Storyboard? _lightAnimation;
    private Color? _lastLightColor;

    private void PaintReceiverLight()
    {
        bool waiting = ReceiverOperation != null ||
            ReceiverStatus is AppShellStatusKind.Starting or AppShellStatusKind.Connecting;
        Color color = waiting ? Color.FromArgb(255, 33, 137, 255) :
            ReceiverStatus == AppShellStatusKind.Running ? Color.FromArgb(255, 0, 181, 119) :
            Color.FromArgb(255, 242, 74, 83);
        if (_lastLightColor == color) return;
        _lastLightColor = color;
        _lightAnimation?.Stop();
        LightCore.Background = new SolidColorBrush(color);
        LightHalo.Color = Color.FromArgb(94, color.R, color.G, color.B);
        LightFade.Color = Color.FromArgb(0, color.R, color.G, color.B);
        if (!new UISettings().AnimationsEnabled) return;

        var storyboard = new Storyboard();
        void Animate(DependencyObject target, string property, double from, double to,
            int milliseconds, bool pulse = false)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, Duration = new Duration(TimeSpan.FromMilliseconds(milliseconds)),
                EasingFunction = new CubicEase { EasingMode = pulse ? EasingMode.EaseInOut : EasingMode.EaseOut },
                AutoReverse = pulse, FillBehavior = FillBehavior.Stop
            };
            if (pulse) animation.RepeatBehavior = RepeatBehavior.Forever;
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }
        if (waiting)
            Animate(ReceiverLight, "Opacity", 0.35, 1, 800, true);
        else
        {
            Animate(LightTransform, "ScaleX", 0, 1, 740);
            Animate(LightTransform, "TranslateY", 4, 0, 340);
            Animate(ReceiverLight, "Opacity", 1, 0.75, 1700);
        }
        _lightAnimation = storyboard;
        storyboard.Begin();
    }
}
