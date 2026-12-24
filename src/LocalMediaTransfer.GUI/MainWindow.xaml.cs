using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using LocalMediaTransfer.GUI.AppServices;
using LocalMediaTransfer.GUI.Features.Dashboard;
using LocalMediaTransfer.GUI.Models;
using LocalMediaTransfer.GUI.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LocalMediaTransfer.GUI
{
    /// <summary>
    /// Main window shell. App lifecycle and server orchestration live in AppShellController.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        private readonly AppWindow _appWindow;
        private readonly AppShellController _controller;
        private bool _isForceClosing;
        private bool _trayDisposed;
        private AppShellStatusKind _shellStatus = AppShellStatusKind.Stopped;
        public bool IsNativeTransferActive { get; private set; }
        internal string OutgoingText { get; private set; } = "";
        internal double OutgoingPercent { get; private set; }
        internal bool OutgoingIndeterminate { get; private set; }
        internal event Action? OutgoingChanged;
        internal bool Receiving => PipeClient.IsConnected && PipeClient.LatestMetrics?.Metrics.IsActive == true;
        internal bool TransferBusy => IsNativeTransferActive || Receiving;
        private bool _wasReceiving;

        internal void ShowOutgoing(string label, double percent, bool checking)
        {
            bool starting = !IsNativeTransferActive;
            IsNativeTransferActive = true;
            OutgoingText = label;
            OutgoingPercent = percent;
            OutgoingIndeterminate = checking;
            if (starting) ReceiverChanged?.Invoke();
            OutgoingChanged?.Invoke();
        }

        internal void EndOutgoing()
        {
            if (!IsNativeTransferActive) return;
            IsNativeTransferActive = false;
            OutgoingText = "";
            OutgoingChanged?.Invoke();
            ReceiverChanged?.Invoke();
        }
        public event Action? NativeTransferCancellationRequested;
        public event Action<int>? PendingApprovalsChanged;
        public int PendingApprovalCount { get; private set; }

        public MainWindow()
        {
            ShowWindowCommand = new RelayCommand(ShowWindowFromTray);
            ExitApplicationCommand = new AsyncRelayCommand(ExitFromTrayAsync);
            InitializeComponent();
            Title = ApplicationEnvironment.Current.DisplayName;
            TrayIcon.ToolTipText = ApplicationEnvironment.Current.DisplayName;
            TestEnvironmentBanner.Visibility = ApplicationEnvironment.Current.IsTest
                ? Visibility.Visible
                : Visibility.Collapsed;

            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWnd);
            _appWindow = AppWindow.GetFromWindowId(windowId);
            _appWindow.Title = ApplicationEnvironment.Current.DisplayName;
            WindowChromeService.ApplyStartupChrome(_appWindow);
            _appWindow.Closing += AppWindow_Closing;

            _controller = new AppShellController(
                DispatcherQueue,
                () => Content?.XamlRoot,
                SetShellStatus);
            _controller.PendingApprovalCountChanged += count =>
            {
                PendingApprovalCount = count;
                TrayIcon.ToolTipText = count > 0
                    ? $"{ApplicationEnvironment.Current.DisplayName} — {count} approval pending"
                    : ApplicationEnvironment.Current.DisplayName;
                PendingApprovalsChanged?.Invoke(count);
            };

            NavView.PaneOpened += OnNavPaneStateChanged;
            NavView.PaneClosed += OnNavPaneStateChanged;
            NavView.DisplayModeChanged += OnNavDisplayModeChanged;
            Closed += MainWindow_Closed;

            PipeClient.NativeReconnected += name => DispatcherQueue.TryEnqueue(() =>
            {
                AddNetworkLog($"Saved PC reconnected: {name}");
                NotifyVerified("Saved PC reconnected", $"{name} verified its pairing. No files have been approved.");
            });
            ReceiverChanged += PaintReceiverLight;
            ReceiverChanged += () => LiveBadge.Visibility = TransferBusy ? Visibility.Visible : Visibility.Collapsed;
            PipeClient.MetricsReceived += _ => DispatcherQueue.TryEnqueue(() =>
            {
                if (_wasReceiving == Receiving) return;
                _wasReceiving = Receiving;
                ReceiverChanged?.Invoke();
            });
            _controller.Start();
            UpdateStatusIndicatorPresentation();

            ContentFrame.Navigate(typeof(DashboardPage), this);
            NavView.SelectedItem = NavView.MenuItems[0];

            ScheduleLifecycleSmokeAction();
        }

        public ServerManager ServerManager => _controller.ServerManager;
        public PipeClient PipeClient => _controller.PipeClient;
        public string CurrentToken
        {
            get => _controller.CurrentToken;
            set => _controller.CurrentToken = value;
        }
        public ObservableCollection<LogEntry> NetworkLogs => _controller.NetworkLogs;
        public ICommand ShowWindowCommand { get; }
        public ICommand ExitApplicationCommand { get; }

        public void AddNetworkLog(string message, DateTimeOffset? timestamp = null)
        {
            _controller.AddNetworkLog(message, timestamp);
        }

        public Task RestartServerAsync(string logMessage, bool suppressDisconnectLog = false)
        {
            if (TransferBusy)
                return DialogService.ShowMessageAsync(Content.XamlRoot, "Transfer in progress",
                    "Restart the local receiver after the transfer finishes to apply the change.");
            return _controller.RestartServerAsync(logMessage, suppressDisconnectLog);
        }

        private int _noticeVersion;
        internal async void NotifyVerified(string title, string message)
        {
            int version = ++_noticeVersion;
            ConnectionNotice.Title = title;
            ConnectionNotice.Message = message;
            ConnectionNotice.IsOpen = true;
            await Task.Delay(5000);
            if (version == _noticeVersion && !_isForceClosing) ConnectionNotice.IsOpen = false;
        }

        internal AppShellStatusKind ReceiverStatus => _shellStatus;
        internal event Action? ReceiverChanged;
        internal string? ReceiverOperation { get; private set; }
        internal bool IsStoppingReceiver { get; private set; }

        internal async Task ChangeReceiverAsync(bool restart)
        {
            if (ReceiverOperation != null || _shellStatus is AppShellStatusKind.Starting or
                AppShellStatusKind.Connecting or AppShellStatusKind.Conflict) return;

            bool start = _shellStatus == AppShellStatusKind.Stopped;
            if ((!start || restart) && TransferBusy) return;
            IsStoppingReceiver = !restart && !start;
            ReceiverOperation = restart ? "Restarting receiver…" : start ? "Starting receiver…" : "Stopping receiver…";
            ReceiverChanged?.Invoke();
            try
            {
                if (restart) await RestartServerAsync("Receiver restart requested.", true);
                else if (start) ServerManager.Start();
                else { await ServerManager.StopAsync(); AddNetworkLog("Server stopped."); }
                SetShellStatus(restart || start ? AppShellStatusKind.Starting : AppShellStatusKind.Stopped);
            }
            catch (Exception ex)
            {
                SetShellStatus(AppShellStatusKind.Error);
                AddNetworkLog("Receiver control failed: " + ex.Message);
            }
            finally
            {
                IsStoppingReceiver = false;
                ReceiverOperation = null;
                ReceiverChanged?.Invoke();
            }
        }

        private void SetShellStatus(AppShellStatusKind status)
        {
            _shellStatus = status;
            ReceiverChanged?.Invoke();
            switch (status)
            {
                case AppShellStatusKind.Starting:
                    StatusDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
                    StatusText.Text = "Starting...";
                    break;
                case AppShellStatusKind.Connecting:
                    StatusDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
                    StatusText.Text = "Connecting...";
                    break;
                case AppShellStatusKind.Running:
                    StatusDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorSuccessBrush"];
                    StatusText.Text = "Local receiver ready";
                    break;
                case AppShellStatusKind.Conflict:
                    StatusDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
                    StatusText.Text = "Receiver conflict";
                    break;
                case AppShellStatusKind.Error:
                    StatusDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
                    StatusText.Text = "Receiver error";
                    break;
                default:
                    StatusDot.Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
                    StatusText.Text = "Local receiver off";
                    break;
            }
            ToolTipService.SetToolTip(StatusIndicatorContainer, StatusText.Text);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StatusDot, StatusText.Text);
        }

        private void RootGrid_ActualThemeChanged(FrameworkElement sender, object args)
        {
            SetShellStatus(_shellStatus);
        }

        private async void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            await CleanupForExitAsync();
        }

        private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_controller.IsClosing || _isForceClosing)
            {
                return;
            }

            if (IsNativeTransferActive)
            {
                args.Cancel = true;
                _ = ConfirmCancelAndExitAsync();
                return;
            }

            if (!TrayService.IsMinimizeToTrayEnabled()) return;

            args.Cancel = true;
            sender.Hide();
            _controller.AddNetworkLog("Window hidden to tray.");
            TrayService.ShowExplanationOnce(TrayIcon);
        }

        private async Task ExitFromTrayAsync()
        {
            if (_controller.IsClosing)
            {
                return;
            }

            if (IsNativeTransferActive && !await ConfirmCancelTransferAsync()) return;
            _isForceClosing = true;
            _controller.AddNetworkLog("Exiting from tray.");
            await CleanupForExitAsync();
            Close();
            Application.Current.Exit();
        }

        private async Task ConfirmCancelAndExitAsync()
        {
            if (!await ConfirmCancelTransferAsync()) return;
            _isForceClosing = true;
            await CleanupForExitAsync();
            Close();
            Application.Current.Exit();
        }

        private async Task<bool> ConfirmCancelTransferAsync()
        {
            _appWindow.Show();
            XamlRoot? root = Content?.XamlRoot;
            if (root == null) return false;
            bool confirmed = await DialogService.ConfirmAsync(
                root,
                "Cancel active transfer and exit?",
                "Files still transferring will be cancelled. Minimizing to the tray keeps transfers running.",
                "Cancel Transfer and Exit",
                "Keep Running");
            if (confirmed) NativeTransferCancellationRequested?.Invoke();
            return confirmed;
        }

        private async Task CleanupForExitAsync()
        {
            _appWindow.Closing -= AppWindow_Closing;
            _lightAnimation?.Stop();
            await _controller.CleanupForExitAsync();
            DisposeTrayIconBestEffort();
        }

        private void DisposeTrayIconBestEffort()
        {
            if (_trayDisposed)
            {
                return;
            }

            _trayDisposed = true;
            try
            {
                TrayIcon.Dispose();
            }
            catch
            {
                // Best-effort tray cleanup during process exit.
            }
        }

        private void ScheduleLifecycleSmokeAction()
        {
            if (!AppLifecycleService.TryGetSmokeExitDelay(out var delayMs))
            {
                return;
            }

            _ = AppLifecycleService.RunDelayedAsync(delayMs, ExitFromTrayAsync);
        }

        private void ShowWindowFromTray()
        {
            if (!_controller.IsClosing)
            {
                _appWindow.Show();
            }
        }

        private void OnNavPaneStateChanged(NavigationView sender, object args)
        {
            UpdateStatusIndicatorPresentation();
        }

        private void OnNavDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
        {
            UpdateStatusIndicatorPresentation();
        }

        private void UpdateStatusIndicatorPresentation()
        {
            StatusIndicatorPresenter.Update(NavView, StatusText, StatusIndicatorPanel, StatusIndicatorContainer);
        }

        private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (args.SelectedItemContainer is NavigationViewItem item)
            {
                var tag = item.Tag?.ToString();
                var pageType = NavigationService.ResolvePage(tag);
                if (pageType != null)
                {
                    ContentFrame.Navigate(pageType, this);
                }
            }
        }
    }
}
