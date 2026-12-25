using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using LocalMediaTransfer.GUI.AppServices;
using LocalMediaTransfer.GUI.Services;

namespace LocalMediaTransfer.GUI.Features.Settings
{
    /// <summary>
    /// Settings page for configuring the application.
    /// </summary>
    public sealed partial class SettingsPage : Page
    {
        private MainWindow? _mainWindow;
        private bool _isInitializing;
        public SettingsViewModel ViewModel { get; } = new();

        public SettingsPage()
        {
            InitializeComponent();
            DataContext = ViewModel;
            _isInitializing = true;
            LoadSettings();
            _isInitializing = false;
            ThemeSelector.SelectionChanged += ThemeSelector_SelectionChanged;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            
            if (e.Parameter is MainWindow mainWindow)
            {
                _mainWindow = mainWindow;
                mainWindow.DiscoveryChanged += RefreshDiscovery;
                mainWindow.ReceiverChanged += RefreshTransferGuard;
                RefreshTransferGuard();

                _isInitializing = true;
                if (mainWindow.Content is FrameworkElement root)
                    ThemeSelector.SelectedIndex = root.RequestedTheme switch
                    {
                        ElementTheme.Light => 1,
                        ElementTheme.Dark => 2,
                        _ => 0
                    };
                UploadPath.Text = mainWindow.ServerManager.UploadDir;
                InsecureHttpToggle.IsOn = mainWindow.ServerManager.AllowInsecureHttp;
                FilenameConflictSelector.SelectedIndex =
                    mainWindow.ServerManager.FilenameConflictPolicy ==
                    FilenameConflictPolicy.Reject
                        ? 1
                        : 0;
                _isInitializing = false;
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            if (_mainWindow != null)
            {
                _mainWindow.ReceiverChanged -= RefreshTransferGuard;
                _mainWindow.DiscoveryChanged -= RefreshDiscovery;
            }
            base.OnNavigatedFrom(e);
        }

        private void RefreshTransferGuard()
        {
            bool unlocked = _mainWindow?.TransferBusy != true;
            BrowseUploadButton.IsEnabled = unlocked && !ApplicationEnvironment.Current.IsTest;
            FilenameConflictSelector.IsEnabled = InsecureHttpToggle.IsEnabled = unlocked;
            BusyHint.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
        }

        private void LoadSettings()
        {
            ViewModel.Load();
            UploadPath.Text = ViewModel.UploadDirectory;
            InsecureHttpToggle.IsOn = ViewModel.AllowInsecureHttp;
            CloseBehaviorSelector.SelectedIndex = ViewModel.MinimizeToTray ? 0 : 1;
            FilenameConflictSelector.SelectedIndex =
                ViewModel.FilenameConflictPolicy == FilenameConflictPolicy.Reject ? 1 : 0;
            NearbyDiscoveryToggle.IsOn = ViewModel.NearbyDesktopDiscovery;
            if (ApplicationEnvironment.Current.IsTest)
            {
                BrowseUploadButton.IsEnabled = false;
                UploadPathDescription.Text =
                    "The test build always saves below its isolated test data root.";
            }
        }

        private async void InsecureHttpToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isInitializing || _mainWindow == null) return;
            var decision = SettingsToggleDecisions.ForHttpFallback(InsecureHttpToggle.IsOn);
            if (decision.RequiresConfirmation)
            {
                if (!await DialogService.ConfirmAsync(
                        XamlRoot,
                        decision.ConfirmationTitle,
                        decision.ConfirmationMessage,
                        "Use HTTP",
                        "Keep disabled"))
                {
                    _isInitializing = true;
                    InsecureHttpToggle.IsOn = false;
                    _isInitializing = false;
                    return;
                }
            }
            if (_mainWindow.TransferBusy)
            {
                _isInitializing = true;
                InsecureHttpToggle.IsOn = _mainWindow.ServerManager.AllowInsecureHttp;
                _isInitializing = false;
                return;
            }
            bool requested = InsecureHttpToggle.IsOn;
            try
            {
                AppSettingsService.AllowInsecureHttp = requested;
            }
            catch
            {
                _isInitializing = true;
                InsecureHttpToggle.IsOn = !requested;
                _isInitializing = false;
                await DialogService.ShowMessageAsync(
                    XamlRoot,
                    "HTTP setting was not changed",
                    "The setting could not be saved locally.");
                return;
            }
            _mainWindow.ServerManager.AllowInsecureHttp = requested;
            await RestartServerAsync(decision.LogMessage(requested), true);
        }

        private async System.Threading.Tasks.Task RestartServerAsync(
            string? logMessage = null,
            bool suppressDisconnectLog = false)
        {
            if (_mainWindow?.ServerManager == null)
            {
                return;
            }

            await _mainWindow.RestartServerAsync(
                string.IsNullOrWhiteSpace(logMessage) ? "Server restarted." : logMessage,
                suppressDisconnectLog);
        }

        private void ThemeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (App.MainWindow?.Content is FrameworkElement rootElement)
            {
                rootElement.RequestedTheme = ThemeSelector.SelectedIndex switch
                {
                    1 => ElementTheme.Light,
                    2 => ElementTheme.Dark,
                    _ => ElementTheme.Default
                };
            }
        }

        private async void FilenameConflictSelector_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (_isInitializing || _mainWindow == null)
            {
                return;
            }

            var policy = FilenameConflictSelector.SelectedIndex == 1
                ? FilenameConflictPolicy.Reject
                : FilenameConflictPolicy.KeepBoth;
            if (_mainWindow.ServerManager.FilenameConflictPolicy == policy)
            {
                return;
            }

            _mainWindow.ServerManager.FilenameConflictPolicy = policy;
            AppSettingsService.FilenameConflictPolicy = policy;

            await RestartServerAsync(
                policy == FilenameConflictPolicy.Reject
                    ? "Filename conflicts will now reject the new file. Restarting server."
                    : "Filename conflicts will now keep both files. Restarting server.",
                suppressDisconnectLog: true);
        }

        private async void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            if (ApplicationEnvironment.Current.IsTest)
            {
                return;
            }
            var folderPath = App.MainWindow == null
                ? null
                : await FolderPickerService.PickFolderPathAsync(App.MainWindow);
            if (_mainWindow?.TransferBusy != true && !string.IsNullOrWhiteSpace(folderPath))
            {
                UploadPath.Text = folderPath;
                AppSettingsService.UploadDirectory = folderPath;

                if (_mainWindow?.ServerManager != null)
                {
                    _mainWindow.ServerManager.UploadDir = folderPath;
                }

                await RestartServerAsync("Save folder changed. Restarting server.", suppressDisconnectLog: true);
            }
        }

        private void CloseBehaviorSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _mainWindow == null)
            {
                return;
            }

            bool isTray = CloseBehaviorSelector.SelectedIndex == 0;
            AppSettingsService.MinimizeToTray = isTray;

            _mainWindow.AddNetworkLog(
                isTray
                    ? "Close behavior set to minimize to tray."
                    : "Close behavior set to exit application.");
        }

        private void RefreshDiscovery()
        {
            _isInitializing = true;
            NearbyDiscoveryToggle.IsOn = AppSettingsService.NearbyDesktopDiscovery;
            _isInitializing = false;
        }

        private async void NearbyDiscoveryToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isInitializing || _mainWindow == null) return;
            NearbyDiscoveryToggle.IsEnabled = false;
            try { await _mainWindow.ChangeDiscoveryAsync(NearbyDiscoveryToggle.IsOn); }
            finally { RefreshDiscovery(); NearbyDiscoveryToggle.IsEnabled = true; }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool useDesktopLayout = ResponsiveLayoutDecisions.UseDesktopPage(e.NewSize.Width);
            RootLayout.Padding = new Thickness(useDesktopLayout ? 24 : 16);
        }
    }
}
