using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Threading;
using System;
using System.IO;
using System.Linq;
using LocalMediaTransfer.GUI.AppServices;
using LocalMediaTransfer.GUI.Services;
using LocalMediaTransfer.WindowsClient;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LocalMediaTransfer.GUI.Features.Send;

public sealed partial class SendPage : Page
{
    private readonly ObservableCollection<ReceiverItem> _receivers = [];
    private readonly ObservableCollection<ReceiverItem> _nearby = [];
    private readonly ObservableCollection<TransferRow> _files = [];
    private readonly DiscoveryClient _discovery = new();
    private readonly PairingClient _pairing = new();
    private MainWindow? _window;
    private ClientIdentityStore? _identityStore;
    private TrustedReceiverStore? _trustStore;
    private string _clientId = "";
    private TrustedReceiver? _connectedReceiver;
    private IReadOnlyList<TransferSource> _sources = [];
    private CancellationTokenSource? _activity;
    private SendState _state = SendState.Consent;
    private bool _isNavigated;
    private bool _addingFiles;
    private bool _trustStoreCorrupt;
    private bool _identityCorrupt;

    public SendPage()
    {
        InitializeComponent();
        Steps.Configure(false, "1  Receiver", "2  Files", "3  Transfer");
        NavigationCacheMode = NavigationCacheMode.Required;
        NearbyList.ItemsSource = _nearby;
        ReceiverList.ItemsSource = _receivers;
        FilesList.ItemsSource = _files;
        FilePreview.AttachReveal(FilesList);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _isNavigated = true;
        if (e.Parameter is not MainWindow window) return;
        window.SenderPage = this;
        if (_window is not null && (_connectedReceiver != null || _addingFiles || IsTransferActive() || _state is SendState.Pairing or SendState.Searching))
        {
            _window.NativeTransferCancellationRequested -= OnNativeTransferCancellationRequested;
            _window.NativeTransferCancellationRequested += OnNativeTransferCancellationRequested;
            return;
        }
        _window = window;
        _window.NativeTransferCancellationRequested -= OnNativeTransferCancellationRequested;
        _window.NativeTransferCancellationRequested += OnNativeTransferCancellationRequested;
        string root = Path.Combine(ApplicationEnvironment.Current.DataRoot, "windows-client");
        _identityStore = new ClientIdentityStore(root);
        _trustStore = new TrustedReceiverStore(root, ApplicationEnvironment.Current.Name);
        InitializeSender();
    }

    internal bool BusyForUnpair => IsTransferActive() || _addingFiles || _state is SendState.Pairing or SendState.Searching;
    internal void Unpaired(string id)
    {
        if (_connectedReceiver?.ServerId == id) _connectedReceiver = null;
        if (_connectedReceiver == null && LoadRememberedReceivers())
            SetState(SendState.ReceiverSelected, "Pairing removed. Choose a receiver.");
    }

    private void InitializeSender()
    {
        _connectedReceiver = null;
        _trustStoreCorrupt = false;
        _identityCorrupt = false;
        _clientId = "";
        _receivers.Clear();
        _nearby.Clear();
        try
        {
            _clientId = _identityStore!.LoadOrCreate();
        }
        catch (NativeClientException exception) when (exception.Code == "client_identity_corrupt")
        {
            _identityCorrupt = true;
            _connectedReceiver = null;
            SetError(exception.Message);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _connectedReceiver = null;
            SetError("The sender identity could not be opened. " + exception.Message);
            return;
        }
        if (!LoadRememberedReceivers()) return;
        SetState(AppSettingsService.NearbySenderDiscoveryConsent
            ? SendState.ReceiverSelected : SendState.Consent,
            _receivers.Count == 0 ? "Scan nearby or enter an address to find a PC." :
                $"{_receivers.Count} saved on this PC. No scan has run. Reconnect to verify a saved PC.");
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _isNavigated = false;
        ResetDropHint();
        if (_window is not null && !IsTransferActive())
            _window.NativeTransferCancellationRequested -= OnNativeTransferCancellationRequested;
    }

    private bool LoadRememberedReceivers()
    {
        _receivers.Clear();
        _nearby.Clear();
        try
        {
            foreach (TrustedReceiver receiver in _trustStore!.Load()
                .OrderByDescending(item => item.LastSeen))
                _receivers.Add(ReceiverItem.Remembered(receiver));
            _trustStoreCorrupt = false;
            return true;
        }
        catch (NativeClientException exception)
        {
            ShowReceiverError(exception);
            return false;
        }
    }

    private async void ResetIdentity_Click(object sender, RoutedEventArgs e)
    {
        ResetIdentityButton.IsEnabled = false;
        try
        {
            if (!await DialogService.ConfirmAsync(XamlRoot, "Reset sender identity?",
                "This clears saved receiver connections on this computer. Pair with each receiver again. " +
                "Receivers may still list the old pairing, which you can remove on each receiver.",
                "Reset Identity", "Cancel", ContentDialogButton.Close)) return;

            if (!await DialogService.ConfirmAsync(XamlRoot, "Clear unreadable pairings?",
                "Remove local saved destinations and pair again?", "Clear", "Cancel")) return;
            _trustStore!.ClearAfterUserConfirmation();
            _identityStore!.ResetInvalid();
            InitializeSender();
        }
        catch (Exception exception) { SetError(exception.Message); }
        finally { ResetIdentityButton.IsEnabled = true; }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_window?.Unpairing == true) return;
        if (!AppSettingsService.NearbySenderDiscoveryConsent)
        {
            bool consent;
            try
            {
                consent = await DialogService.ConfirmAsync(XamlRoot,
                    "Find nearby Windows computers?",
                    "Local Media Transfer will scan up to 1,024 private IPv4 addresses on active local adapters. Discovery packets contain no credentials. VPNs, guest Wi-Fi, and firewall rules can prevent discovery.",
                    "Allow Scan", "Cancel", ContentDialogButton.Primary);
            }
            catch (Exception exception)
            {
                SetError(exception.Message);
                return;
            }
            if (!consent) return;
            AppSettingsService.NearbySenderDiscoveryConsent = true;
        }

        _activity?.Cancel();
        _activity = new CancellationTokenSource();
        SetState(SendState.Searching, "Searching active private networks…");
        ScanButton.IsEnabled = false;
        try
        {
            IReadOnlyList<DiscoveredReceiver> found = await _discovery.ScanAsync(
                ApplicationEnvironment.Current.Name,
                ApplicationEnvironment.Current.DiscoveryPort,
                _activity.Token);
            IReadOnlyList<TrustedReceiver> trusted = _trustStore!.Load();
            _receivers.Clear();
            _nearby.Clear();
            foreach (TrustedReceiver saved in trusted.OrderByDescending(item => item.LastSeen))
            {
                DiscoveredReceiver? live = found.FirstOrDefault(item => item.ServerId == saved.ServerId);
                _receivers.Add(ReceiverItem.Remembered(saved, live));
            }
            foreach (DiscoveredReceiver receiver in found.Where(item =>
                trusted.All(saved => saved.ServerId != item.ServerId)))
                _nearby.Add(ReceiverItem.FromDiscovered(receiver));

            if (found.Count == 0 && _receivers.Count > 0)
                SetState(SendState.ReceiverSelected, "No PCs found nearby. Saved PCs are still listed. Reconnect to check availability.");
            else if (_receivers.Count + _nearby.Count == 0)
                SetState(SendState.Error,
                    "No receivers found. Check discovery consent, receiver readiness, private-network firewall access, VPN settings, and guest-network isolation. You can rescan or enter a private IPv4 address manually.");
            else
                SetState(SendState.ReceiverSelected,
                    $"{found.Count} found nearby. Discovery does not connect or approve a transfer.");
        }
        catch (OperationCanceledException) { SetState(SendState.Cancelled, "Scan cancelled."); }
        catch (Exception exception) { ShowReceiverError(exception); }
    }

    private async void ManualAddress_Click(object sender, RoutedEventArgs e)
    {
        if (_window?.Unpairing == true) return;
        var input = new TextBox
        {
            Header = "Private IPv4 address and optional HTTPS port",
            PlaceholderText = "192.168.1.24:8443"
        };
        AutomationProperties.SetName(input, "Receiver private IPv4 address");
        var dialog = new ContentDialog
        {
            Title = "Enter receiver address",
            Content = input,
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };
        try
        {
            if (await DialogService.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        }
        catch (Exception exception)
        {
            SetError(exception.Message);
            return;
        }
        if (!DiscoveryClient.TryParseManualAddress(input.Text,
            ApplicationEnvironment.Current.HttpsPort, out string address, out int port))
        {
            SetError("Enter a private/local IPv4 address with an optional port. Public addresses and DNS names are not allowed.");
            return;
        }
        _activity?.Cancel(); _activity = new CancellationTokenSource();
        SetState(SendState.Searching, "Checking the receiver identity…");
        try
        {
            DiscoveredReceiver receiver = await _pairing.ProbeManualAsync(address, port,
                ApplicationEnvironment.Current.Name, _activity.Token);
            TrustedReceiver? trusted = _trustStore!.Load().FirstOrDefault(item =>
                item.ServerId == receiver.ServerId);
            var item = trusted is null ? ReceiverItem.FromDiscovered(receiver) :
                ReceiverItem.Remembered(trusted, receiver);
            var target = trusted == null ? _nearby : _receivers;
            var previous = target.FirstOrDefault(r => (r.Trusted?.ServerId ?? r.Discovered?.ServerId) == receiver.ServerId);
            if (previous != null) target.Remove(previous);
            target.Insert(0, item);
            (trusted == null ? NearbyList : ReceiverList).ScrollIntoView(item);
            SetState(SendState.ReceiverSelected,
                "Manual address verified. Pairing and certificate verification are still required.");
        }
        catch (OperationCanceledException) { SetState(SendState.Cancelled, "Receiver check canceled."); }
        catch (Exception exception) { await ShowConnectionErrorAsync(exception.Message); }
    }

    private void ManageDevices_Click(object sender, RoutedEventArgs e) => _window?.ManageDevices();

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (BusyForUnpair || _window?.Unpairing == true || _connectedReceiver != null) return;
        if (sender is not Button { DataContext: ReceiverItem selected }) return;
        _connectedReceiver = null;
        if (selected.IdentityChanged)
        {
            await ShowConnectionErrorAsync("The receiver identity changed. Unpair this receiver and pair again.");
            return;
        }
        if (selected.Trusted is not null)
        {
            _activity?.Cancel(); _activity = new CancellationTokenSource();
            SetState(SendState.Pairing, "Checking the saved connection…");
            try
            {
                var verified = await _pairing.VerifyReceiverAsync(selected.Trusted, _activity.Token, interactive: true);
                _trustStore!.Upsert(verified);
                _connectedReceiver = verified;
                SetState(_sources.Count > 0 ? SendState.FileSelection : SendState.Connected,
                    $"Verified {verified.Name} using its saved pairing. Each transfer needs approval.");
                _window?.AddNetworkLog($"Windows receiver verified: {verified.Name}");
                _window?.NotifyVerified("Reconnected", $"{verified.Name} verified your saved pairing.");
            }
            catch (OperationCanceledException) { SetState(SendState.Cancelled, "Connection check canceled."); }
            catch (Exception exception) { await ShowConnectionErrorAsync(exception.Message); }
            return;
        }
        if (selected.Discovered?.NativeWindows is null)
        {
            await ShowConnectionErrorAsync("This receiver does not advertise Windows transfer. Check its app version or use Browser transfer.");
            return;
        }

        _activity?.Cancel(); _activity = new CancellationTokenSource();
        SetState(SendState.Pairing, "Creating a first-pairing request…");
        try
        {
            var live = await _pairing.ProbeManualAsync(selected.Discovered.Address,
                selected.Discovered.HttpsPort, ApplicationEnvironment.Current.Name, _activity.Token);
            if (live.ServerId != selected.Discovered.ServerId ||
                !string.Equals(live.AdvertisedCertificateFingerprint,
                    selected.Discovered.AdvertisedCertificateFingerprint, StringComparison.OrdinalIgnoreCase))
                throw new NativeClientException("receiver_identity_changed", "The receiver changed after scanning. Scan again.");
            if (live.NativeWindows?.PairingAvailable != true)
                throw new NativeClientException("pairing_closed",
                    "On the receiving PC, open Receive → Open pairing. Then select Pair computer again.");
            PairingSession session = await _pairing.StartAsync(live with { Name = selected.Discovered.Name },
                _clientId, Environment.MachineName, _activity.Token);
            bool matches = await DialogService.ConfirmAsync(XamlRoot,
                "Compare the security code",
                $"Security code\n\n{session.SecurityCode}\n\nConfirm only if the receiver shows exactly the same code.",
                "Codes Match", "Codes Differ", ContentDialogButton.Primary);
            if (!matches)
            {
                try { await _pairing.RejectAsync(session, _activity.Token); }
                catch { /* Preserve the local mismatch as the primary error. */ }
                throw new NativeClientException("security_code_mismatch",
                    "Pairing was cancelled because the security codes did not match.");
            }
            await _pairing.ConfirmAsync(session, _activity.Token);
            SetState(SendState.Pairing, "Waiting for approval on the receiver…");
            TrustedReceiver trusted = await _pairing.WaitForApprovalAsync(session,
                _activity.Token);
            trusted = await _pairing.VerifyReceiverAsync(trusted, _activity.Token);
            _trustStore!.Upsert(trusted);
            _connectedReceiver = trusted;
            if (!LoadRememberedReceivers()) return;
            SetState(_sources.Count > 0 ? SendState.FileSelection : SendState.Connected,
                $"Paired with {trusted.Name}. Each transfer needs approval.");
            if (XamlRoot is { } root) await DialogService.ShowPairingSuccessAsync(root, trusted.Name);
        }
        catch (OperationCanceledException) { SetState(SendState.Cancelled, "Pairing cancelled."); }
        catch (Exception exception) { await ShowConnectionErrorAsync(exception.Message); }
    }

    private async System.Threading.Tasks.Task ShowConnectionErrorAsync(string message)
    {
        SetError(message);
        if (XamlRoot is not { } root) return;
        if (message.Contains("incompatible Windows transfer protocol", StringComparison.Ordinal))
        {
            if (await DialogService.ConfirmAsync(root, "Windows versions are incompatible", message,
                    "Check for updates", "Close"))
                await WindowsUpdateCheck.ShowAsync(root);
            return;
        }
        await DialogService.ShowMessageAsync(root, "Could not connect to the Windows receiver", message, "Close");
    }

    private async void Forget_Click(object sender, RoutedEventArgs e)
    {
        if (_state is SendState.Pairing or SendState.Searching || IsTransferActive()) return;
        try { await ForgetSelectedAsync((sender as Button)?.DataContext as ReceiverItem); }
        catch (Exception exception) { ShowReceiverError(exception); }
    }

    private async System.Threading.Tasks.Task ForgetSelectedAsync(ReceiverItem? selected)
    {
        if (_trustStoreCorrupt)
        {
            if (!await DialogService.ConfirmAsync(XamlRoot, "Clear unreadable pairings?",
                "Remove local saved destinations and pair again?", "Clear", "Cancel")) return;
            _trustStore!.ClearAfterUserConfirmation();
            if (!LoadRememberedReceivers()) return;
            SetState(SendState.ReceiverSelected,
                "Corrupt saved trust was cleared. Pair receivers again before sending.");
            return;
        }
        if (selected?.Trusted == null) return;
        if (_window == null || _trustStore == null) return;
        var message = await _window.UnpairAsync(_trustStore, selected.Trusted);
        if (message != null && _connectedReceiver == null && !BusyForUnpair) SetState(SendState.ReceiverSelected, message);
    }

    private void ChangeReceiver_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditSelection()) return;
        _connectedReceiver = null;
        InitializeSender();
        Scroller.ChangeView(null, 0, null, true);
    }

    private bool CanEditSelection() => !_addingFiles && _connectedReceiver != null &&
        SendStateMachine.CanSelectFiles(_state);

    private readonly Storyboard _dropMotion = new();
    private bool _dropHover, _dropReady;

    private void DropHint_Entered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        UpdateDropHint(true, _dropReady);

    private void DropHint_Exited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        UpdateDropHint(false, _dropReady);

    private void Files_DragLeave(object sender, DragEventArgs e) => ResetDropHint();

    private void ResetDropHint() => UpdateDropHint(false, false);

    private void UpdateDropHint(bool hover, bool ready)
    {
        if (_dropHover == hover && _dropReady == ready) return;
        _dropHover = hover;
        _dropReady = ready;
        DropTitle.Text = ready ? "Release to add files" : "Drop files here";
        DropCaption.Text = ready ? "Individual files only" : "Or click to browse this PC";

        double y = DropArrow.Y, opacity = DropGlow.Opacity;
        _dropMotion.Stop();
        DropArrow.Y = ready ? 3 : hover ? -3 : 0;
        DropGlow.Opacity = ready ? 1 : hover ? 0.32 : 0;
        if (!IsLoaded || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;

        _dropMotion.Children.Clear();
        void Animate(DependencyObject target, string property, double from, double to)
        {
            var transition = new DoubleAnimation
            {
                From = from, To = to, Duration = TimeSpan.FromMilliseconds(ready || hover ? 180 : 130),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            };
            Storyboard.SetTarget(transition, target);
            Storyboard.SetTargetProperty(transition, property);
            _dropMotion.Children.Add(transition);
        }
        Animate(DropArrow, "Y", y, DropArrow.Y);
        Animate(DropGlow, "Opacity", opacity, DropGlow.Opacity);
        _dropMotion.Begin();
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = CanEditSelection() && e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy : DataPackageOperation.None;
        UpdateDropHint(false, e.AcceptedOperation == DataPackageOperation.Copy);
        e.Handled = true;
    }

    private async void Files_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ResetDropHint();
        if (!CanEditSelection() || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var data = e.DataView;
            await AddFilesAsync(async () =>
            {
                var items = await data.GetStorageItemsAsync();
                if (items.Any(item => item is not StorageFile))
                    throw new InvalidOperationException("Drop individual files. Folders cannot be added.");
                return items.Cast<StorageFile>().ToArray();
            });
        }
        finally { deferral.Complete(); }
    }

    private async void ChooseFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_window == null || !CanEditSelection()) return;
        await AddFilesAsync(async () =>
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(_window));
            return await picker.PickMultipleFilesAsync();
        });
    }

    private async System.Threading.Tasks.Task AddFilesAsync(
        Func<System.Threading.Tasks.Task<IReadOnlyList<StorageFile>>> pick)
    {
        _addingFiles = true;
        string previousMessage = StatusBar.Message;
        SetState(_state, previousMessage);
        try
        {
            var picked = await pick();
            if (picked.Count == 0) return;
            if (picked.Any(file => string.IsNullOrWhiteSpace(file.Path)))
                throw new InvalidOperationException("Save the files to this PC before adding them.");
            var paths = SendStateMachine.NewPaths(_sources.Select(file => file.Path),
                picked.Select(file => file.Path));
            if (paths.Length == 0)
            {
                SetState(SendState.FileSelection, "These files are already in the list.");
                return;
            }
            if (paths.Length + _files.Count > NativeTransferClient.MaxSelectionFiles)
                throw new InvalidOperationException("Select no more than 10,000 files in total.");
            SetState(_state, "Checking selected files…");
            var additions = await System.Threading.Tasks.Task.Run(() =>
            {
                string session = "win-" + NativeSecurity.GenerateHex(16);
                var valid = new List<TransferSource>();
                var display = new List<TransferRow>();
                foreach (string path in paths)
                {
                    try
                    {
                        var source = NativeTransferClient.PrepareFiles([path], session).Single();
                        valid.Add(source);
                        display.Add(new TransferRow(source.Name, "Ready", source.Path, source.FileId,
                            FormatBytes(source.SizeBytes)));
                    }
                    catch (Exception exception) when (exception is NativeClientException or IOException or UnauthorizedAccessException)
                    {
                        display.Add(new TransferRow(Path.GetFileName(path), "Failed: " + exception.Message, null,
                            "failed-" + Guid.NewGuid().ToString("N"), "—"));
                    }
                }
                return (valid, display);
            });
            _sources = _sources.Concat(additions.valid).ToArray();
            foreach (var item in additions.display) _files.Add(item);
            SelectionSummary.Text = $"{_files.Count:N0} selected · {_sources.Count:N0} ready · {FormatBytes(_sources.Sum(file => file.SizeBytes))}";
            SetState(_files.Count == _sources.Count ? SendState.FileSelection : SendState.Error,
                _files.Count == _sources.Count ? "Files ready for approval." : "Only ready files will be sent. Review unavailable files below.");
        }
        catch (Exception exception) { SetError(exception.Message); }
        finally
        {
            _addingFiles = false;
            SetState(_state, StatusBar.Message);
        }
    }

    private void ClearFiles_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditSelection()) return;
        ClearSelection();
    }

    private void ClearSelection()
    {
        _sources = []; _files.Clear();
        SelectionSummary.Text = "No files selected";
        ClearFilesButton.IsEnabled = false;
        SetState(_connectedReceiver is null ? SendState.ReceiverSelected : SendState.Connected,
            "File selection cleared.");
    }

    private void RemoveFile_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditSelection() || sender is not Button { Tag: string fileId }) return;
        TransferRow? display = _files.FirstOrDefault(item => item.FileId == fileId);
        if (display is not null) _files.Remove(display);
        _sources = _sources.Where(item => item.FileId != fileId).ToArray();
        SelectionSummary.Text = _files.Count == 0 ? "No files selected" :
            $"{_files.Count:N0} selected · {_sources.Count:N0} ready · {FormatBytes(_sources.Sum(file => file.SizeBytes))}";
        ClearFilesButton.IsEnabled = _files.Count > 0;
        SetState(_connectedReceiver == null ? SendState.ReceiverSelected : _sources.Count > 0 ? SendState.FileSelection : SendState.Connected,
            _sources.Count > 0 ? "Selection updated." : "Choose at least one transferable file.");
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_window?.Unpairing == true || !CanEditSelection() || _connectedReceiver is null || _sources.Count == 0) return;
        var receiver = _connectedReceiver;
        var requested = DateTimeOffset.UtcNow;
        bool skipExact = SkipDuplicatesSwitch.IsOn;
        long? planned = null;
        long acknowledged = 0;
        var attempt = new TransferReport.Context(null, _window?.ReceiverStatus.ToString(), skipExact, [],
            requested, SelectedFiles: _sources.Count, SelectedBytes: _sources.Sum(f => f.SizeBytes));
        _activity?.Cancel(); _activity = new CancellationTokenSource();
        SetState(SendState.WaitingForApproval, "Waiting for approval on the receiver…");
        TransferProgress.Value = 0;
        Percent.Text = "Waiting for approval";
        _window?.ShowOutgoing($"Waiting for {receiver.Name} to approve", 0, true);
        TransferScope.Text = _window?.ReceiverStatus == AppShellStatusKind.Stopped
            ? "Receiving on this PC is off. Sending still works. Use Cancel to stop this transfer."
            : "Sending to another PC. Use Cancel to stop this transfer.";
        Scroller.ChangeView(null, 0, null, true);
        bool acceptProgress = true;
        bool payloadStarted = false;
        var rowsById = _files.Select((file, index) => (file.FileId, index))
            .ToDictionary(row => row.FileId, row => row.index);
        var progress = new Progress<NativeTransferProgress>(value =>
        {
            if (!acceptProgress || value.AcknowledgedBytes < acknowledged || (value.Checking && payloadStarted)) return;
            payloadStarted |= !value.Checking;
            acknowledged = value.AcknowledgedBytes;
            attempt = attempt with { ProcessedFiles = value.TerminalFiles,
                LastPhase = value.Checking ? "duplicate check" : "upload" };
            if (!value.Checking) planned = value.PlannedBytes;
            if (_state != SendState.Uploading) SetState(SendState.Uploading, "Sending files");
            TransferHeading.Text = value.Checking ? $"Checking duplicates on {receiver.Name}" :
                $"Sending to {receiver.Name}  ·  {value.CurrentMBps:F1} MB/s";
            double percent = SendStateMachine.BytePercent(value.AcknowledgedBytes, value.PlannedBytes);
            TransferProgress.Value = Math.Max(TransferProgress.Value, percent);
            Percent.Text = $"{Math.Floor(TransferProgress.Value * 10) / 10:N1}%";
            var elapsed = TimeSpan.FromMilliseconds(value.ElapsedMs);
            TransferProgress.IsIndeterminate = value.Checking;
            if (value.Checking) Percent.Text = "Checking files";
            ProgressText.Text = $"Elapsed {(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}  ·  " +
                (value.Checking ? "" : $"{FormatBytes(value.AcknowledgedBytes)} sent of {FormatBytes(value.PlannedBytes)}  ·  ") +
                $"{value.TerminalFiles}/{value.TotalFiles} files processed";
            _window?.ShowOutgoing($"{TransferHeading.Text}  ·  {Percent.Text}\n{ProgressText.Text}", TransferProgress.Value, value.Checking);
            if (value.File is not null)
            {
                if (rowsById.TryGetValue(value.File.FileId, out int index))
                    _files[index] = _files[index] with
                    { StateText = value.File.State.ToString() };
            }
        });
        try
        {
            attempt = attempt with { LastPhase = "verify receiver" };
            _connectedReceiver = await _pairing.VerifyReceiverAsync(receiver, _activity.Token);
            attempt = attempt with { LastPhase = "configuration and approval" };
            receiver = _connectedReceiver;
            NativeTransferSummary summary = await new NativeTransferClient().SendSelectionAsync(
                _connectedReceiver, _sources, skipExact,
                progress, _activity.Token);
            acceptProgress = false;
            _window?.EndOutgoing();
            var completed = summary.Files.Where(file => file.State == TransferFileState.Completed).ToArray();
            var completedIds = completed.Select(file => file.FileId).ToHashSet();
            int skipped = summary.Files.Count(file => file.State == TransferFileState.Skipped);
            int failed = summary.Files.Count(file => file.State == TransferFileState.Failed);
            int cancelled = summary.Files.Count(file => file.State == TransferFileState.Cancelled);
            long completedBytes = _sources.Where(file => completedIds.Contains(file.FileId)).Sum(file => file.SizeBytes);
            string totals = $"{completed.Length:N0} sent · {skipped:N0} skipped · {failed:N0} failed" +
                (cancelled > 0 ? $" · {cancelled:N0} canceled" : "");
            string title = summary.Cancelled ? "Transfer canceled" :
                failed > 0 ? "Transfer completed with issues" : "Transfer complete";
            if (!summary.Cancelled) TransferProgress.Value = 100;
            foreach (var result in summary.Files)
            {
                if (rowsById.TryGetValue(result.FileId, out int index))
                    _files[index] = _files[index] with { StateText = result.State.ToString() };
            }
            SetState(summary.Cancelled ? SendState.Cancelled :
                failed > 0 ? SendState.Mixed : SendState.Completed, totals);
            var details = summary.Files.Select(file => new TransferRow(file.Name, file.State switch
                    {
                        TransferFileState.Completed => file.SavedName is { } name && name != file.Name ? $"Sent as {name}" : "Sent",
                        TransferFileState.Skipped => "Skipped (already on receiver)",
                        TransferFileState.Cancelled => "Canceled",
                        _ => "Failed"
                    }, rowsById.TryGetValue(file.FileId, out var rowIndex) ? _files[rowIndex].LocalPath : null)).ToArray();
            var sizes = _sources.ToDictionary(f => f.FileId, f => f.SizeBytes);
            var items = summary.Files.Select((f, index) => new TransferReport.Item(index + 1, sizes[f.FileId],
                f.State.ToString(), f.ErrorCode, f.State == TransferFileState.Completed ? f.SavedName != null && f.SavedName != f.Name : null,
                f.Stats?.AcknowledgedBytes, f.Stats?.Chunks, f.Stats?.Retries, f.Stats?.ElapsedMs, f.Stats?.LastHttpStatus,
                f.State == TransferFileState.Skipped ? (f.Stats == null ? "preflight" : "finalization") : null)).ToArray();
            var context = attempt with { Correlation = TransferReport.Correlate(summary.RequestId), Items = items,
                PlannedBytes = summary.PlannedBytes, ApprovalMs = summary.ApprovalMs, DuplicateCheckMs = summary.CheckMs,
                LastPhase = summary.Cancelled ? attempt.LastPhase : "finished", ProcessedFiles = summary.Files.Count - cancelled,
                ChunkBytes = summary.ChunkBytes, ParallelFiles = summary.ParallelFiles };
            if (!summary.Cancelled && failed == 0)
            {
                if (_files.Count == _sources.Count) ClearSelection();
                else
                {
                    var readyIds = sizes.Keys.ToHashSet();
                    var invalid = _files.Where(file => !readyIds.Contains(file.FileId)).ToArray();
                    _files.Clear();
                    foreach (var row in invalid) _files.Add(row);
                    _sources = [];
                    SelectionSummary.Text = $"{invalid.Length:N0} unavailable · 0 ready";
                    SetState(SendState.Mixed, "Ready files processed. Review the unavailable files still in your list.");
                }
            }
            await TransferResultDialog.ShowAsync(XamlRoot ?? _window?.Content?.XamlRoot, title,
                $"{FormatBytes(completedBytes)} in completed files", details,
                counts: new(completed.Length, skipped, failed, cancelled), completedBytes: completedBytes,
                timing: new(summary.ElapsedMs, summary.AverageMBps, summary.PeakMBps),
                acknowledgedBytes: summary.AcknowledgedBytes, context: context);
        }
        catch (NativeClientException exception) when (exception.Code == "transfer_denied")
        {
            acceptProgress = false;
            _window?.EndOutgoing();
            SetError("The receiver declined the transfer. No files were sent.");
            await TransferResultDialog.ShowAsync(XamlRoot ?? _window?.Content?.XamlRoot, "Transfer declined",
                    $"The receiver declined the transfer. 0 of {_sources.Count:N0} files sent.", [], counts: new(0, 0, 0, _sources.Count), completedBytes: 0, context: attempt);
        }
        catch (NativeClientException exception) when (exception.Code == "credential_rejected")
        {
            acceptProgress = false;
            _window?.EndOutgoing();
            _connectedReceiver = null;
            await TransferReports.SaveAsync(false, "Trust revoked", null, null, null, exception.Code, acknowledged, attempt);
            await ShowConnectionErrorAsync("Receiver trust was revoked. Your files remain selected; pair again to resend.");
        }
        catch (OperationCanceledException)
        {
            acceptProgress = false;
            _window?.EndOutgoing();
            SetState(SendState.Cancelled, "Canceled before any files were sent.");
            await TransferResultDialog.ShowAsync(XamlRoot ?? _window?.Content?.XamlRoot, "Transfer canceled",
                    $"0 of {_sources.Count:N0} files sent.", [], counts: new(0, 0, 0, _sources.Count), completedBytes: 0, context: attempt);
        }
        catch (NativeClientException exception) when (exception.Code == "unsupported_windows_version")
        {
            acceptProgress = false;
            _window?.EndOutgoing();
            await TransferReports.SaveAsync(false, "Incompatible receiver", null, null, null, exception.Code, acknowledged, attempt);
            await ShowConnectionErrorAsync(exception.Message);
        }
        catch (Exception exception)
        {
            acceptProgress = false;
            _window?.EndOutgoing();
            SetError(exception.Message);
            await TransferReports.SaveAsync(false, "Transfer failed", null, null, null,
                exception is NativeClientException native ? native.Code : exception.GetType().Name, acknowledged,
                attempt with { PlannedBytes = planned, HttpStatus = (int?)(exception as NativeClientException)?.StatusCode,
                    Retryable = (exception as NativeClientException)?.Retryable });
        }
        finally
        {
            acceptProgress = false;
            if (_window is not null)
            {
                _window.EndOutgoing();
                if (!_isNavigated)
                    _window.NativeTransferCancellationRequested -=
                        OnNativeTransferCancellationRequested;
            }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _activity?.Cancel();
    private void OnNativeTransferCancellationRequested() => _activity?.Cancel();
    private bool IsTransferActive() => _state is SendState.Preparing or
        SendState.WaitingForApproval or SendState.Uploading;

    private void SetState(SendState state, string message)
    {
        if (state == SendState.Searching) _connectedReceiver = null;
        _state = state;
        bool choosing = _connectedReceiver == null;
        bool transferring = IsTransferActive();
        bool checking = state is SendState.Searching or SendState.Pairing;
        static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        ReceiverCard.Visibility = Show(choosing);
        DestinationCard.Visibility = Show(!choosing);
        if (transferring && TransferCard.Visibility != Visibility.Visible ||
            !choosing && !transferring && FileCard.Visibility != Visibility.Visible)
            Scroller.ChangeView(null, 0, null, true);
        FileCard.Visibility = Show(!choosing && !transferring);
        TransferCard.Visibility = Show(transferring);
        SendButton.Visibility = ApprovalHint.Visibility = Show(!choosing && !transferring);
        TransferActions.Visibility = Show(!choosing || checking);
        CancelButton.Visibility = Show(transferring || checking);
        DropHint.Visibility = Show(!_addingFiles);
        DropHint.IsEnabled = CanEditSelection();
        if (!DropHint.IsEnabled) ResetDropHint();
        ListContainer.Visibility = Show(_files.Count > 0);
        StatusBar.IsOpen = state is SendState.Error or SendState.Mixed or SendState.Cancelled or SendState.Completed;
        ReceiverHint.Text = message;
        if (!checking && choosing && _files.Count > 0)
            ReceiverHint.Text += $" Your selection of {_files.Count:N0} files will be kept.";
        TransferHeading.Text = transferring ? message : "";
        TransferProgress.IsIndeterminate = state == SendState.WaitingForApproval;
        DestinationName.Text = _connectedReceiver?.Name ?? "";
        DestinationAddress.Text = choosing ? "" : DestinationName.Text == _connectedReceiver!.Address
            ? "Verified pairing" : $"Verified pairing  ·  {_connectedReceiver.Address}";
        Steps.Select(choosing ? 0 : transferring ? 2 : 1);
        ConnectionProgress.Visibility = checking || _addingFiles
            ? Visibility.Visible : Visibility.Collapsed;
        ConnectionProgress.IsIndeterminate = ConnectionProgress.Visibility == Visibility.Visible;
        StatusBar.Title = StateTitle(state);
        StatusBar.Message = message;
        StatusBar.Severity = state == SendState.Error ? InfoBarSeverity.Error :
            state is SendState.Connected or SendState.Completed or SendState.FileSelection ? InfoBarSeverity.Success :
            state is SendState.Mixed or SendState.Cancelled ? InfoBarSeverity.Warning :
            InfoBarSeverity.Informational;
        ProgressText.Text = state == SendState.WaitingForApproval ? SelectionSummary.Text : "";
        ChooseFilesButton.IsEnabled = ChangeButton.IsEnabled = CanEditSelection();
        SendButton.IsEnabled = CanEditSelection() &&
            SendStateMachine.CanSend(state, _sources.Count);
        CancelButton.IsEnabled = state is SendState.Searching or SendState.Pairing or
            SendState.WaitingForApproval or SendState.Uploading or SendState.Preparing;
        bool busy = state is SendState.Preparing or SendState.WaitingForApproval or
            SendState.Uploading or SendState.Pairing or SendState.Searching;
        busy |= _addingFiles;
        SkipDuplicatesSwitch.IsEnabled = !busy;
        FilesList.IsEnabled = !busy;
        ClearFilesButton.IsEnabled = !busy && _files.Count > 0;
        bool canChooseReceiver = !busy && _clientId.Length > 0 && !_trustStoreCorrupt;
        ReceiverList.IsEnabled = NearbyList.IsEnabled = canChooseReceiver;
        HelpCard.Visibility = Show(choosing);
        ReceiverList.Visibility = Show(_receivers.Count > 0);
        NearbyList.Visibility = Show(_nearby.Count > 0);
        NoSaved.Visibility = Show(_receivers.Count == 0);
        NoNearby.Visibility = Show(_nearby.Count == 0);
        NoNearby.Text = checking ? "Checking receivers…" : "Scan or enter an address to find a new PC.";
        ForgetButton.Visibility = Show(_trustStoreCorrupt);
        ForgetButton.IsEnabled = !busy && _trustStoreCorrupt;

        ScanButton.IsEnabled = canChooseReceiver;
        ManualAddressButton.IsEnabled = canChooseReceiver;
        ResetIdentityButton.Visibility = _identityCorrupt ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetError(string message) => SetState(SendState.Error, message);

    private void ShowReceiverError(Exception exception)
    {
        if (exception is NativeClientException { Code: "trust_store_corrupt" })
        {
            _trustStoreCorrupt = true;
            _connectedReceiver = null;
            _receivers.Clear();
            _nearby.Clear();
        }
        SetError(exception.Message);
    }

    private static string StateTitle(SendState state) => state switch
    {
        SendState.Searching => "Searching",
        SendState.Pairing => "Pairing",
        SendState.Connected => "Receiver connected",
        SendState.FileSelection => "Files selected",
        SendState.WaitingForApproval => "Waiting for receiver approval",
        SendState.Uploading => "Uploading",
        SendState.Completed => "Completed",
        SendState.Mixed => "Completed with some failures",
        SendState.Cancelled => "Cancelled",
        SendState.Error => "Action needed",
        _ => "Choose a receiver"
    };

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 640;
        ReceiverActions.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
        FileActions.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
        TransferActions.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
        RootPanel.Padding = narrow ? new Thickness(12, 12, 12, 20) :
            new Thickness(20, 20, 20, 24);
    }

    private static string FormatBytes(long bytes) => TransferReport.FormatSize(bytes);

    public sealed class ReceiverItem
    {
        private ReceiverItem(DiscoveredReceiver? discovered, TrustedReceiver? trusted,
            bool changed)
        {
            Discovered = discovered; Trusted = trusted; IdentityChanged = changed;
            string name = SendStateMachine.DisplayName(trusted?.Name, discovered?.Name, discovered?.Address ?? trusted?.Address);
            string address = discovered?.Address ?? trusted?.Address ?? "Unavailable";
            DisplayName = name;
            Details = changed ? $"{address} · Identity changed — pair again" :
                trusted is not null ? discovered == null ? $"Saved on this PC  ·  {address}" :
                    $"Saved and found nearby  ·  {address}" :
                discovered?.NativeWindows is { PairingAvailable: true }
                    ? $"{address} · Windows pairing is open" :
                discovered?.SupportsNativeWindows == true
                    ? $"{address} · Windows pairing is closed" :
                $"{address} · Browser transfer available";
            if (name == address) Details = Details.Replace(address, "").Trim(' ', '·');
        }
        public DiscoveredReceiver? Discovered { get; }
        public TrustedReceiver? Trusted { get; }
        public bool IdentityChanged { get; }
        public string Action => Trusted != null ? "Reconnect" : "Pair computer";
        public Visibility CanUnpair => Trusted == null ? Visibility.Collapsed : Visibility.Visible;
        public string DisplayName { get; }
        public string Details { get; }

        public static ReceiverItem FromDiscovered(DiscoveredReceiver receiver) =>
            new(receiver, null, false);
        public static ReceiverItem Remembered(TrustedReceiver trusted,
            DiscoveredReceiver? discovered = null)
        {
            bool changed = discovered is not null &&
                !string.IsNullOrWhiteSpace(discovered.AdvertisedCertificateFingerprint) &&
                !string.Equals(discovered.AdvertisedCertificateFingerprint,
                    trusted.CertificateFingerprint, StringComparison.OrdinalIgnoreCase);
            TrustedReceiver effective = discovered is null || changed ? trusted : trusted with
            { Address = discovered.Address, HttpsPort = discovered.HttpsPort, Name = SendStateMachine.DisplayName(trusted.Name, discovered.Name, discovered.Address) };
            return new(discovered, effective, changed);
        }
    }
}
