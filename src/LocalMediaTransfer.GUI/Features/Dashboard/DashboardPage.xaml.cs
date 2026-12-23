using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Navigation;
using LocalMediaTransfer.GUI.Services;
using LocalMediaTransfer.GUI.AppServices;

namespace LocalMediaTransfer.GUI.Features.Dashboard
{
    /// <summary>
    /// Dashboard page showing transfer stats, QR code for connection, and speed graph.
    /// </summary>
    public sealed partial class DashboardPage : Page
    {
        private PipeClient? _pipeClient;
        private bool _isUpdatingConnectionMode;
        private bool _isDashboardInitialized;
        private MainWindow? _mainWindow;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pairingTimer;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _browserLinkTimer;
        private int _pairingSecondsRemaining;
        private bool _isPairingWindowOpen;

        public DashboardViewModel ViewModel { get; } = new();

        public DashboardPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Required;
            ActualThemeChanged += (_, _) => RenderReceiver();
            DataContext = ViewModel;
            _isDashboardInitialized = true;
            ConnectionModeSelector.SelectionChanged += ConnectionModeSelector_SelectionChanged;
            
            NearbyReceiverToggle.IsOn = AppSettingsService.NearbyDesktopDiscovery;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            if (e.Parameter is MainWindow mainWindow)
            {
                _mainWindow = mainWindow;
                mainWindow.ReceiverChanged += RenderReceiver;
                _pipeClient = mainWindow.PipeClient;
                _pipeClient.ConnectionChanged += OnPipeConnectionChanged;
                _pipeClient.BrowserLinkConsumed += OnBrowserLinkConsumed;
                mainWindow.PendingApprovalsChanged += OnPendingApprovalsChanged;
                OnPendingApprovalsChanged(mainWindow.PendingApprovalCount);
                
                // The mobile pairing QR is always available. Browser credentials are
                // created only by the user's explicit flyout action.
                if (_ready && mainWindow.ReceiverStatus == AppShellStatusKind.Running)
                    _ = RefreshIosPairingAsync(mainWindow);
                RenderReceiver();
                if (ViewModel.IsBrowserLinkFresh)
                {
                    if (ViewModel.MarkBrowserLinkConsumed(
                        _pipeClient.BrowserLinkConsumptionVersion))
                        _ = UpdateBrowserLinkPresentationAsync(refreshQr: false);
                    else
                        StartBrowserLinkCountdown();
                }
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);

            if (_pipeClient != null)
            {
                _pipeClient.ConnectionChanged -= OnPipeConnectionChanged;
                _pipeClient.BrowserLinkConsumed -= OnBrowserLinkConsumed;
            }
            if (_mainWindow != null)
            {
                _mainWindow.PendingApprovalsChanged -= OnPendingApprovalsChanged;
                _mainWindow.ReceiverChanged -= RenderReceiver;
            }
            _browserLinkTimer?.Stop();
        }

        private async Task RefreshIosPairingAsync(MainWindow mainWindow)
        {
            try
            {
                if (!_isDashboardInitialized)
                {
                    return;
                }

                await ViewModel.RefreshIosPairingAsync(
                    mainWindow.ServerManager,
                    mainWindow.CurrentToken,
                    Environment.MachineName);

                if (ConnectionModePanel == null ||
                    ConnectionModeSelector == null ||
                    ConnectionUrl == null ||
                    QrCodeImage == null)
                {
                    return;
                }

                _isUpdatingConnectionMode = true;
                ConnectionModePanel.Visibility = ViewModel.IsConnectionModeVisible
                    ? Microsoft.UI.Xaml.Visibility.Visible
                    : Microsoft.UI.Xaml.Visibility.Collapsed;
                ConnectionModeSelector.SelectedIndex = ViewModel.SelectedConnectionModeIndex;
                _isUpdatingConnectionMode = false;

                if (_ready && !string.IsNullOrWhiteSpace(ViewModel.QrPayload))
                {
                    var image = await QrCodeService.CreateBitmapAsync(ViewModel.QrPayload);
                    if (_ready) QrCodeImage.Source = image;
                }
            }
            catch (Exception ex)
            {
                ViewModel.SetConnectionError(ex.Message);
                if (ConnectionUrl != null)
                {
                    ConnectionUrl.Text = ViewModel.ConnectionUrl;
                }
            }
        }

        private bool _ready;
        private void RenderReceiver()
        {
            if (_mainWindow is not { } window) return;
            bool ready = window.ReceiverStatus == AppShellStatusKind.Running && window.ReceiverOperation == null;
            bool offline = window.IsStoppingReceiver ||
                (window.ReceiverOperation == null && window.ReceiverStatus is AppShellStatusKind.Stopped or
                    AppShellStatusKind.Error or AppShellStatusKind.Conflict);
            ReadinessBadge.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                offline ? "SystemFillColorCriticalBackgroundBrush" : "LmtTint"];
            Readiness.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                offline ? "SystemFillColorCriticalBrush" : "LmtAccent"];
            Readiness.Text = window.ReceiverOperation ?? (window.ReceiverStatus switch
            {
                AppShellStatusKind.Running => "Ready",
                AppShellStatusKind.Starting => "Starting…",
                AppShellStatusKind.Connecting => "Verifying…",
                AppShellStatusKind.Stopped => "Stopped",
                AppShellStatusKind.Conflict => "Receiver conflict",
                _ => "Receiver error"
            });
            NearbyReceiverToggle.IsEnabled = ready;
            BrowserTransferButton.IsEnabled = ready;
            if (!ready)
            {
                _ready = false;
                _pairingTimer?.Stop();
                _isPairingWindowOpen = false;
                SetPairingControls(false, false);
                NativeReceiverStatus.Text = "Pairing is unavailable until the receiver is ready.";
                ViewModel.ExpireBrowserLink("Start the receiver before creating a browser link.");
                _browserLinkTimer?.Stop();
                QrCodeImage.Source = null;
                _ = UpdateBrowserLinkPresentationAsync(refreshQr: false);
            }
            else if (!_ready)
            {
                _ready = true;
                SetPairingControls(false, false);
                NativeReceiverStatus.Text = "Pairing closed. Saved PCs can reconnect. Open pairing for a new PC.";
                _ = RefreshIosPairingAsync(window);
            }
        }

        private void CopyUrl_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (ViewModel.IsBrowserLinkFresh)
            {
                ViewModel.CopyConnectionUrl();
            }
        }

        private async void ConnectionModeHelp_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            await DialogService.ShowMessageAsync(
                XamlRoot,
                "Which connection type should I use?",
                "Use encrypted HTTPS whenever the browser can accept this receiver's local certificate. Use unencrypted HTTP only for a local browser that cannot continue over the self-signed HTTPS connection. HTTP must be enabled in Settings and exposes the transfer to the local network.");
        }

        private async void ConnectionModeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingConnectionMode)
            {
                return;
            }

            ViewModel.SelectedConnectionModeIndex = ConnectionModeSelector.SelectedIndex;
            if (ViewModel.IsBrowserLinkFresh)
            {
                ViewModel.ApplyBrowserConnectionMode();
                await UpdateBrowserLinkPresentationAsync(refreshQr: true);
            }
        }

        private async Task RefreshQrImageAsync()
        {
            if (QrCodeImage != null && !string.IsNullOrWhiteSpace(ViewModel.QrPayload))
            {
                QrCodeImage.Source = await QrCodeService.CreateBitmapAsync(ViewModel.QrPayload);
            }
        }

        private void CopyToken_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            ViewModel.CopySessionToken();
        }

        private void OpenBrowser_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (ViewModel.IsBrowserLinkFresh)
            {
                ViewModel.OpenConnectionUrl();
            }
        }

        private async void RefreshBrowserLink_Click(object sender, RoutedEventArgs e)
        {
            if (App.MainWindow is not MainWindow mainWindow)
            {
                return;
            }

            RefreshBrowserLinkButton.IsEnabled = false;
            try
            {
                await ViewModel.CreateBrowserLinkAsync(
                    mainWindow.ServerManager,
                    mainWindow.PipeClient);
                await UpdateBrowserLinkPresentationAsync(refreshQr: true);
                StartBrowserLinkCountdown();
            }
            catch (Exception exception)
            {
                ViewModel.SetBrowserLinkError(exception.Message);
                await UpdateBrowserLinkPresentationAsync(refreshQr: false);
            }
            finally
            {
                RefreshBrowserLinkButton.IsEnabled = true;
            }
        }

        private async void BrowserTransferFlyout_Opened(object sender, object e)
        {
            await UpdateBrowserLinkPresentationAsync(refreshQr: ViewModel.IsBrowserLinkFresh);
        }

        private void OnBrowserLinkConsumed(long consumptionVersion) =>
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (!ViewModel.MarkBrowserLinkConsumed(consumptionVersion)) return;
                _browserLinkTimer?.Stop();
                await UpdateBrowserLinkPresentationAsync(refreshQr: false);
            });

        private void StartBrowserLinkCountdown()
        {
            _browserLinkTimer?.Stop();
            _browserLinkTimer = DispatcherQueue.CreateTimer();
            _browserLinkTimer.Interval = TimeSpan.FromSeconds(1);
            _browserLinkTimer.Tick += async (_, _) =>
                await UpdateBrowserLinkPresentationAsync(refreshQr: false);
            _browserLinkTimer.Start();
        }

        private async Task UpdateBrowserLinkPresentationAsync(bool refreshQr)
        {
            bool active = ViewModel.IsBrowserLinkFresh;
            if (!active && ViewModel.BrowserLinkExpiresAtUtc != DateTimeOffset.MinValue &&
                ViewModel.BrowserLinkRemainingSeconds == 0)
            {
                ViewModel.ExpireBrowserLink(
                    "This browser link expired. Create a new link when the other device is ready.");
                _browserLinkTimer?.Stop();
            }

            active = ViewModel.IsBrowserLinkFresh;
            ConnectionUrl.Text = ViewModel.ConnectionUrl;
            CopyUrlBtn.IsEnabled = active;
            OpenBrowserBtn.IsEnabled = active;
            BrowserLinkPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            BrowserQrPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            OpenBrowserBtn.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumnSpan(RefreshBrowserLinkButton, active ? 1 : 2);
            RefreshBrowserLinkButton.Content = active
                ? "Replace one-time link"
                : ViewModel.BrowserLinkWasConsumed
                    ? "Create link for another device"
                    : "Create one-time link";
            BrowserLinkStatusText.Text = active
                ? $"Waiting for first use · expires in {BrowserTransferSession.FormatRemaining(ViewModel.BrowserLinkRemainingSeconds)}"
                : ViewModel.BrowserLinkWasConsumed
                    ? "Connected · one-time link used"
                    : ViewModel.ConnectionUrl.StartsWith("Error:", StringComparison.Ordinal)
                        ? "Link creation failed · check the receiver and try again"
                        : "No active link · create one when you are ready to share";

            if (active && refreshQr)
            {
                try
                {
                    BrowserQrCodeImage.Source = await QrCodeService.CreateBitmapAsync(
                        ViewModel.ConnectionUrl);
                }
                catch (Exception)
                {
                    App.LogDiagnostic(
                        "BrowserTransfer",
                        "The browser QR could not be rendered.");
                    BrowserQrPanel.Visibility = Visibility.Collapsed;
                    BrowserLinkStatusText.Text +=
                        " · QR unavailable; copy the link instead";
                }
            }
            else if (!active)
            {
                BrowserQrCodeImage.Source = null;
            }
        }

        private void OpenUploadFolder_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            ViewModel.OpenUploadFolder();
        }

        private async void PairWindows_Click(object sender, RoutedEventArgs e)
        {
            if (_pipeClient == null || !_pipeClient.IsConnected)
            {
                await DialogService.ShowMessageAsync(XamlRoot,
                    "Receiver is not ready",
                    "Wait until the local server is running, then try again.");
                return;
            }
            SetPairingControls(isOpen: false, isBusy: true);
            try
            {
                PipeCommandAcknowledgement result =
                    await _pipeClient.BeginNativePairingAcknowledgedAsync();
                NativeReceiverStatus.Text = result.Success
                    ? "Pairing is open for two minutes. On the sending computer, open Send and scan or enter this computer's private IPv4 address."
                    : "Pairing could not be opened: " + result.Error;
                if (result.Success)
                    StartPairingCountdown();
                else
                    SetPairingControls(isOpen: false, isBusy: false);
            }
            catch (Exception exception)
            {
                SetPairingControls(isOpen: false, isBusy: false);
                NativeReceiverStatus.Text =
                    "Pairing could not be opened: " + exception.Message;
            }
        }

        private void StartPairingCountdown()
        {
            _pairingTimer?.Stop();
            _pairingSecondsRemaining = 120;
            _isPairingWindowOpen = true;
            SetPairingControls(isOpen: true, isBusy: false);
            _pairingTimer = DispatcherQueue.CreateTimer();
            _pairingTimer.Interval = TimeSpan.FromSeconds(1);
            _pairingTimer.Tick += async (_, _) =>
            {
                if (!_isPairingWindowOpen) return;
                _pairingSecondsRemaining--;
                if (_pairingSecondsRemaining > 0)
                {
                    NativeReceiverStatus.Text = PairingCountdownText();
                    return;
                }
                await CloseWindowsPairingAsync(userRequested: false);
            };
            _pairingTimer.Start();
        }

        private async void CloseWindowsPairing_Click(object sender, RoutedEventArgs e) =>
            await CloseWindowsPairingAsync(userRequested: true);

        private async Task CloseWindowsPairingAsync(bool userRequested)
        {
            if (!_isPairingWindowOpen) return;

            _pairingTimer?.Stop();
            SetPairingControls(isOpen: true, isBusy: true);
            PipeCommandAcknowledgement result;
            try
            {
                result = _pipeClient?.IsConnected == true
                    ? await _pipeClient.EndNativePairingAcknowledgedAsync()
                    : PipeCommandAcknowledgement.Failed(
                        "The authenticated local receiver service is disconnected.");
            }
            catch (Exception exception)
            {
                result = PipeCommandAcknowledgement.Failed(exception.Message);
            }

            if (result.Success || !userRequested)
            {
                _isPairingWindowOpen = false;
                _pairingSecondsRemaining = 0;
                SetPairingControls(isOpen: false, isBusy: false);
                NativeReceiverStatus.Text =
                    "Pairing closed. Saved PCs can reconnect. Open pairing for a new PC.";
                return;
            }

            SetPairingControls(isOpen: true, isBusy: false);
            NativeReceiverStatus.Text =
                "Pairing could not be closed: " + result.Error +
                " It will close automatically when the timer expires.";
            _pairingTimer?.Start();
        }

        private void SetPairingControls(bool isOpen, bool isBusy)
        {
            PairWindowsButton.Content = isBusy && !isOpen
                ? "Opening pairing…"
                : isOpen ? "Pairing open" : "Pair a Windows computer";
            PairWindowsButton.IsEnabled = _ready && !isOpen && !isBusy;
            CloseWindowsPairingButton.Visibility = isOpen
                ? Visibility.Visible
                : Visibility.Collapsed;
            CloseWindowsPairingButton.IsEnabled = isOpen && !isBusy;
        }

        private string PairingCountdownText() =>
            $"Windows pairing open · {_pairingSecondsRemaining / 60}:{_pairingSecondsRemaining % 60:D2} remaining";

        private void OnPendingApprovalsChanged(int count) => DispatcherQueue.TryEnqueue(() =>
            PendingApprovalsText.Text = count == 0 ? "No approvals pending" :
                $"{count} approval{(count == 1 ? "" : "s")} pending");

        private void OnPipeConnectionChanged(bool connected) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_ready) return;
            if (connected && _isPairingWindowOpen)
            {
                SetPairingControls(isOpen: true, isBusy: false);
                NativeReceiverStatus.Text = PairingCountdownText();
                return;
            }

            if (!connected && _isPairingWindowOpen)
            {
                _pairingTimer?.Stop();
                _isPairingWindowOpen = false;
                _pairingSecondsRemaining = 0;
                SetPairingControls(isOpen: false, isBusy: false);
            }
            NativeReceiverStatus.Text = connected
                ? "Pairing closed. Saved PCs can reconnect. Open pairing for a new PC."
                : "Not ready. Waiting for the authenticated local receiver service.";
        });

        private async void NearbyReceiverToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isDashboardInitialized) return;
            bool enabled = NearbyReceiverToggle.IsOn;
            AppSettingsService.NearbyDesktopDiscovery = enabled;
            if (_pipeClient?.IsConnected == true)
            {
                PipeCommandAcknowledgement result =
                    await _pipeClient.SetDiscoveryEnabledAcknowledgedAsync(enabled);
                if (!result.Success)
                {
                    NearbyReceiverToggle.IsOn = !enabled;
                    AppSettingsService.NearbyDesktopDiscovery = !enabled;
                    NativeReceiverStatus.Text = "Discovery setting was not applied: " + result.Error;
                }
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool useDesktopLayout = ResponsiveLayoutDecisions.UseDesktopPage(e.NewSize.Width);
            RootLayout.Padding = useDesktopLayout
                ? new Thickness(20, 20, 20, 24)
                : new Thickness(16, 16, 16, 24);
            NativeReceiverActions.Orientation = e.NewSize.Width < 640
                ? Orientation.Vertical
                : Orientation.Horizontal;

            ConnectionMethodsColumn1.Width = new GridLength(1, GridUnitType.Star);
            ConnectionMethodsColumn2.Width = useDesktopLayout
                ? new GridLength(0.8, GridUnitType.Star)
                : new GridLength(0);
            Place(QrCard, 0, 0);
            Place(SecondaryMethodsPanel, useDesktopLayout ? 0 : 1, useDesktopLayout ? 1 : 0);
        }

        private static void Place(FrameworkElement element, int row, int column, int rowSpan = 1)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Grid.SetRowSpan(element, rowSpan);
        }
    }
}
