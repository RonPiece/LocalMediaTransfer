using System;
using System.IO;
using System.Linq;
using LocalMediaTransfer.WindowsClient;
using LocalMediaTransfer.GUI.AppServices;
using LocalMediaTransfer.GUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace LocalMediaTransfer.GUI.Features.Security
{
    /// <summary>
    /// Security page for managing session tokens and managing device trust.
    /// </summary>
    public sealed partial class SecurityPage : Page
    {
        private MainWindow? _mainWindow;
        private PipeClient? _pipeClient;
        private bool _isInitializing;
        private bool _securityActionPending;
        public SecurityViewModel ViewModel { get; } = new();

        public SecurityPage()
        {
            InitializeComponent();
            DataContext = ViewModel;
            ViewModel.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(ViewModel.TlsFingerprint)) HideFingerprint();
            };
            TrustedDevicesList.ItemsSource = ViewModel.TrustedDevices;
            WindowsSenderList.ItemsSource = ViewModel.WindowsSenders;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            if (e.Parameter is MainWindow mainWindow)
            {
                _mainWindow = mainWindow;
                mainWindow.ReceiverChanged += RefreshIdentityActions;
                RefreshIdentityActions();
                _pipeClient = mainWindow.PipeClient;
                ViewModel.ApplySecurityState(mainWindow);
                HideFingerprint();
                _pipeClient.TrustedDevicesReceived += OnTrustedDevicesReceived;
                _pipeClient.ConnectionChanged += TrustConnectionChanged;
                RefreshPairings();
                _isInitializing = true;
                AutoApproveKnownToggle.IsOn = AppSettingsService.AutoApproveKnownDevices;
                _isInitializing = false;
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);

            if (_mainWindow != null)
            {
                _mainWindow.ReceiverChanged -= RefreshIdentityActions;
                HideFingerprint();
                if (_pipeClient != null) _pipeClient.ConnectionChanged -= TrustConnectionChanged;
                if (_pipeClient != null) _pipeClient.TrustedDevicesReceived -= OnTrustedDevicesReceived;
            }
        }

        private void OnTrustedDevicesReceived(System.Collections.Generic.IReadOnlyList<TrustedDeviceData> devices)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_pipeClient?.IsConnected != true) return;
                ViewModel.ReplaceTrustedDevices(devices);
                WindowsSenders.Visibility = ViewModel.WindowsSenders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                IncomingHint.Text = ViewModel.TrustedDevices.Count == 0 ? "No trusted phones." : "";
                IncomingHint.Visibility = ViewModel.TrustedDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        }

        private void RefreshDevices_Click(object sender, RoutedEventArgs e) => RefreshPairings();

        private void TrustConnectionChanged(bool connected) => DispatcherQueue.TryEnqueue(RefreshPairings);

        private void RefreshPairings()
        {
            IncomingHint.Visibility = Visibility.Visible;
            if (_pipeClient?.IsConnected == true)
            {
                IncomingHint.Text = "Loading trusted phones…";
                ViewModel.RefreshTrustedDevices(_pipeClient);
            }
            else
            {
                ViewModel.ReplaceTrustedDevices([]);
                WindowsSenders.Visibility = Visibility.Collapsed;
                IncomingHint.Text = "Start this receiver to see trusted phones and Windows senders.";
            }
            try
            {
                var profile = ApplicationEnvironment.Current;
                var store = new TrustedReceiverStore(Path.Combine(profile.DataRoot, "windows-client"), profile.Name);
                var saved = store.Load().OrderByDescending(item => item.LastSeen)
                    .Select(item => new TrustedDeviceData
                    {
                        DeviceName = item.Name, LastIp = item.Address, ClientType = "windows"
                    }).ToArray();
                SavedList.ItemsSource = saved;
                SavedHint.Text = saved.Length == 0 ? "No destinations saved. Pair a PC from Send." :
                    "Saved destinations are verified when you reconnect. Select a PC in Send to forget it.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NativeClientException)
            {
                SavedList.ItemsSource = null;
                SavedHint.Text = "Could not read saved destinations. Open Send to review the saved pairing.";
            }
        }

        private async void RevokeDevice_Click(object sender, RoutedEventArgs e)
        {
            if (_pipeClient == null || sender is not Button button ||
                button.Tag is not string deviceId || string.IsNullOrWhiteSpace(deviceId))
            {
                return;
            }

            if (!TryBeginSecurityAction()) return;
            try
            {
                string deviceName = (button.DataContext as TrustedDeviceData)?.DeviceName ?? "this device";
                if (!await DialogService.ConfirmAsync(
                    XamlRoot,
                    "Revoke trusted device?",
                    $"{deviceName} will need to be approved again before it can transfer files.",
                    "Revoke",
                    "Cancel"))
                {
                    return;
                }

                PipeCommandAcknowledgement result =
                    await ViewModel.RevokeTrustedDeviceAsync(_pipeClient, deviceId);
                if (!result.Success)
                {
                    await DialogService.ShowMessageAsync(
                        XamlRoot,
                        "Device was not revoked",
                        result.Error);
                    return;
                }
                ViewModel.RefreshTrustedDevices(_pipeClient);
            }
            finally
            {
                EndSecurityAction();
            }
        }

        private async void AutoApproveKnown_Toggled(object sender, RoutedEventArgs e)
        {
            if (_pipeClient == null || _isInitializing) return;
            if (!TryBeginSecurityAction()) return;
            bool requested = AutoApproveKnownToggle.IsOn;
            try
            {
                PipeCommandAcknowledgement result =
                    await ViewModel.SetAutoApproveKnownAsync(_pipeClient, requested);
                if (result.Success) return;

                _isInitializing = true;
                AutoApproveKnownToggle.IsOn = !requested;
                _isInitializing = false;
                await DialogService.ShowMessageAsync(
                    XamlRoot,
                    "Security setting was not changed",
                    result.Error);
            }
            finally
            {
                EndSecurityAction();
            }
        }

        private async void RegenerateToken_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow == null) return;
            if (!TryBeginSecurityAction()) return;
            try
            {
                if (!await DialogService.ConfirmAsync(
                    XamlRoot,
                    "Regenerate session token?",
                    "QR codes and manual connections using the current token will stop working. Already trusted devices remain authorized.",
                    "Regenerate",
                    "Cancel"))
                {
                    return;
                }

                PipeCommandAcknowledgement result =
                    await ViewModel.RegenerateTokenAsync(_mainWindow, _pipeClient);
                if (!result.Success)
                {
                    await DialogService.ShowMessageAsync(
                        XamlRoot,
                        "Session token was not changed",
                        result.Error);
                    return;
                }
                TokenInfoBar.IsOpen = true;

                var timer = DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromSeconds(3);
                timer.IsRepeating = false;
                timer.Tick += (_, _) => TokenInfoBar.IsOpen = false;
                timer.Start();
            }
            finally
            {
                EndSecurityAction();
            }
        }

        private void RefreshIdentityActions()
        {
            bool busy = _mainWindow?.TransferBusy == true;
            ResetIdentityButton.IsEnabled = !_securityActionPending && !busy;
            ResetHint.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool _revealed;
        private void HideFingerprint() => DisplayFingerprint(false);

        private void DisplayFingerprint(bool reveal)
        {
            string value = ViewModel.TlsFingerprint ?? "";
            _revealed = reveal && value.Length > 0;
            TlsFingerprintDisplay.Text = value.Length == 0 ? "Unavailable" :
                _revealed ? value : new string('•', value.Length);
            RevealFingerprint.IsEnabled = value.Length != 0;
            EyeSlash.Visibility = _revealed ? Visibility.Visible : Visibility.Collapsed;
            string label = _revealed ? "Hide SHA-256 fingerprint" : "Show SHA-256 fingerprint";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RevealFingerprint, label);
            ToolTipService.SetToolTip(RevealFingerprint, label);
        }

        private void RevealFingerprint_Click(object sender, RoutedEventArgs e) => DisplayFingerprint(!_revealed);

        private void CopyFingerprint_Click(object sender, RoutedEventArgs e) =>
            ViewModel.CopyFingerprint();

        private async void ResetTlsIdentity_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow == null || _pipeClient == null) return;
            if (!TryBeginSecurityAction()) return;
            try
            {
                await ViewModel.ResetTlsIdentityAsync(XamlRoot, _mainWindow, _pipeClient);
            }
            finally
            {
                EndSecurityAction();
            }
        }

        private bool TryBeginSecurityAction()
        {
            if (_securityActionPending) return false;
            _securityActionPending = true;
            RegenerateTokenButton.IsEnabled = false;
            ResetIdentityButton.IsEnabled = false;
            TrustedDevicesList.IsEnabled = WindowsSenderList.IsEnabled = false;
            AutoApproveKnownToggle.IsEnabled = false;
            return true;
        }

        private void EndSecurityAction()
        {
            _securityActionPending = false;
            RegenerateTokenButton.IsEnabled = true;
            RefreshIdentityActions();
            TrustedDevicesList.IsEnabled = WindowsSenderList.IsEnabled = true;
            AutoApproveKnownToggle.IsEnabled = true;
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool useDesktopLayout = ResponsiveLayoutDecisions.UseDesktopPage(e.NewSize.Width);
            RootLayout.Padding = new Thickness(useDesktopLayout ? 24 : 16);
            IdentityActionsPanel.Orientation = useDesktopLayout
                ? Orientation.Horizontal
                : Orientation.Vertical;
        }
    }
}
