using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace LocalMediaTransfer.GUI.AppServices;

public sealed partial class ReceiverControls : UserControl
{
    private MainWindow? _window;

    public ReceiverControls()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (App.MainWindow is not MainWindow window || _window != null) return;
            _window = window;
            window.ReceiverChanged += Render;
            Render();
        };
        Unloaded += (_, _) =>
        {
            if (_window != null) _window.ReceiverChanged -= Render;
            _window = null;
        };
    }

    private void Render()
    {
        if (_window == null) return;
        var state = _window.ReceiverStatus;
        string? busy = _window.ReceiverOperation ?? (state switch
        {
            AppShellStatusKind.Starting => "Starting receiver…",
            AppShellStatusKind.Connecting => "Verifying receiver…",
            _ => null
        });
        bool off = state == AppShellStatusKind.Stopped;
        bool conflict = state == AppShellStatusKind.Conflict;
        Banner.IsOpen = busy == null && (conflict || state == AppShellStatusKind.Error);
        Banner.Title = conflict ? "Another receiver is running" : "Receiver error";
        Banner.Message = conflict ? "This window does not control the other receiver." :
            "Check the network log or restart the receiver.";
        Banner.Severity = InfoBarSeverity.Error;
        bool locked = !off && _window.TransferBusy;
        Toggle.IsEnabled = busy == null && !conflict && !locked;
        if (locked && !Banner.IsOpen)
        {
            Banner.IsOpen = true;
            Banner.Severity = InfoBarSeverity.Informational;
            Banner.Title = "Transfer in progress";
            Banner.Message = _window.IsNativeTransferActive
                ? "Stop and restart are paused. Use Cancel on Send to stop sending."
                : "Stop and restart are paused while this PC receives files.";
        }
        Restart.Visibility = off || conflict ? Visibility.Collapsed : Visibility.Visible;
        Restart.IsEnabled = Toggle.IsEnabled;
        ActionIcon.Visibility = busy == null ? Visibility.Visible : Visibility.Collapsed;
        StopMark.Visibility = off ? Visibility.Collapsed : Visibility.Visible;
        PlayMark.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
        Spinner.IsActive = busy != null;
        Spinner.Visibility = busy == null ? Visibility.Collapsed : Visibility.Visible;
        ActionText.Text = busy ?? (off ? "Start receiver" : "Stop receiver");
        AutomationProperties.SetName(Toggle, ActionText.Text);
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_window != null) await _window.ChangeReceiverAsync(false);
    }

    private async void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (_window != null) await _window.ChangeReceiverAsync(true);
    }
}
