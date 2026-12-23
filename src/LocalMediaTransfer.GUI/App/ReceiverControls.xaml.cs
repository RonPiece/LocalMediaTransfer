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
        bool ready = state == AppShellStatusKind.Running;
        Banner.Title = busy ?? (off ? "Receiver is off" : ready ? "Receiver is on" :
            conflict ? "Another receiver is running" : "Receiver error");
        Banner.Message = busy != null ? "" : off ? "Start the receiver to accept files on this PC. You can still send." :
            ready ? "New Windows transfers need your approval." :
            conflict ? "This window does not control the other receiver." : "Check the network log or restart the receiver.";
        Banner.Severity = busy != null ? InfoBarSeverity.Informational :
            ready ? InfoBarSeverity.Success : InfoBarSeverity.Error;
        Toggle.IsEnabled = busy == null && !conflict;
        Restart.Visibility = off || conflict ? Visibility.Collapsed : Visibility.Visible;
        Restart.IsEnabled = Toggle.IsEnabled;
        Spinner.IsActive = busy != null;
        Spinner.Visibility = busy == null ? Visibility.Collapsed : Visibility.Visible;
        ActionIcon.Visibility = busy != null ? Visibility.Collapsed : Visibility.Visible;
        ActionIcon.Glyph = off ? "\uE768" : "\uE71A";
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
