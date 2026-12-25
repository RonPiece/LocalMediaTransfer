using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LocalMediaTransfer.GUI.AppServices;

public sealed class SegmentStrip : UserControl
{
    private readonly Grid _track = new() { Padding = new Thickness(4), CornerRadius = new CornerRadius(10) };
    private readonly TranslateTransform _offset = new();
    private readonly Border _marker = new() { CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0,0,0,3) };
    private readonly Storyboard _motion = new();
    private Button[] _tabs = [];
    private int _index;
    private bool _interactive;
    public event Action<int>? Selected;

    public SegmentStrip()
    {
        Content = _track;
        _marker.RenderTransform = _offset;
        _track.Children.Add(_marker);
        _track.SizeChanged += (_, _) => Move(false);
        ActualThemeChanged += (_, _) => Paint();
        Unloaded += (_, _) => _motion.Stop();
        Loaded += (_, _) => Move(false);
    }

    public void Configure(bool interactive, params string[] labels)
    {
        _interactive = interactive;
        _tabs = new Button[labels.Length];
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            _track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tab = new Button { Content = labels[i], Padding = new Thickness(4,6,4,6),
                HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 13,
                IsHitTestVisible = interactive, IsTabStop = interactive, BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            AutomationProperties.SetName(tab, labels[i]);
            tab.Click += (_, _) => { if (_interactive) Select(index); };
            if (interactive) tab.KeyDown += (_, args) =>
            {
                int next = args.Key switch
                {
                    Windows.System.VirtualKey.Left => Math.Max(0, index - 1),
                    Windows.System.VirtualKey.Right => Math.Min(_tabs.Length - 1, index + 1),
                    _ => -1
                };
                if (next < 0) return;
                args.Handled = true;
                Select(next);
                _tabs[next].Focus(FocusState.Keyboard);
            };
            Grid.SetColumn(tab, i);
            _track.Children.Add(tab);
            _tabs[i] = tab;
        }
        Paint();
    }

    public void Select(int index)
    {
        if (index == _index || index < 0 || index >= _tabs.Length) return;
        _index = index;
        Paint();
        Move(true);
        Selected?.Invoke(index);
    }

    private void Paint()
    {
        Brush Get(string key) => (Brush)Application.Current.Resources[key];
        _track.Background = Get("LmtSegmentTrack");
        _marker.Background = Get("LmtCard");
        _marker.BorderBrush = Get("AccentButtonBackground");
        for (int i = 0; i < _tabs.Length; i++)
        {
            _tabs[i].Foreground = Get(i == _index ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            _tabs[i].FontWeight = i == _index ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            AutomationProperties.SetItemStatus(_tabs[i], i == _index ? "Current" : "");
        }
    }

    private void Move(bool animate)
    {
        if (_tabs.Length == 0) return;
        double from = _offset.X;
        _motion.Stop();
        double to = _index * Math.Max(0, _track.ActualWidth - 8) / _tabs.Length;
        _offset.X = to;
        if (!animate || !IsLoaded || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var slide = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(270),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(slide, _offset);
        Storyboard.SetTargetProperty(slide, "X");
        _motion.Children.Clear();
        _motion.Children.Add(slide);
        _motion.Begin();
    }
}
