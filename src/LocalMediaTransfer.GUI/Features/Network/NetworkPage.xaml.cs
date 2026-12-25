using System;
using System.Linq;
using System.Collections.Specialized;
using LocalMediaTransfer.GUI.AppServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LocalMediaTransfer.GUI.Features.Network
{
    /// <summary>
    /// Network page showing network details and connection log.
    /// </summary>
    public sealed partial class NetworkPage : Page
    {
        public NetworkViewModel ViewModel { get; } = new();

        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private MainWindow? _window;

        public NetworkPage()
        {
            InitializeComponent();
            DataContext = ViewModel;
            ConnectionHistory.ItemsSource = ViewModel.History;
            _timer.Tick += (_, _) => UpdateUptime();
            ActualThemeChanged += (_, _) => RebuildHistory();
            Loaded += (_, _) =>
            {
                if (_window != null || App.MainWindow is not MainWindow window) return;
                _window = window;
                ConnectionLog.ItemsSource = window.NetworkLogs;
                window.NetworkLogs.CollectionChanged += OnLogChange;
                RebuildHistory();
                _timer.Start();
                window.ReceiverChanged += RefreshNetwork;
                RefreshNetwork();
            };
            Unloaded += (_, _) =>
            {
                _timer.Stop();
                if (_window == null) return;
                _window.NetworkLogs.CollectionChanged -= OnLogChange;
                _window.ReceiverChanged -= RefreshNetwork;
                _window = null;
            };
        }

        private void RebuildHistory()
        {
            if (_window == null) return;
            ViewModel.RebuildConnectionHistory(_window.NetworkLogs);
            HistoryEmpty.Visibility = ViewModel.History.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnLogChange(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) { RebuildHistory(); return; }
            ViewModel.ApplyNetworkLogChange(e);
            HistoryEmpty.Visibility = ViewModel.History.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateUptime()
        {
            if (_window == null) return;
            Uptime.Text = _window.ReceiverOperation ?? (_window.ReceiverStatus switch
            {
                AppShellStatusKind.Stopped => "Stopped",
                AppShellStatusKind.Starting => "Starting…",
                AppShellStatusKind.Connecting => "Connecting…",
                AppShellStatusKind.Running when _window.ServerManager.Uptime is { } elapsed =>
                    $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}",
                _ => "Unavailable"
            });
        }

        private void RefreshNetwork()
        {
            if (App.MainWindow is not MainWindow window) return;
            UpdateUptime();
            ViewModel.Refresh(window.ServerManager);
            CopyNetworkUrlBtn.IsEnabled = window.ReceiverOperation == null &&
                window.ReceiverStatus == AppShellStatusKind.Running;
        }

        private void CopyLog_Click(object sender, RoutedEventArgs e)
        {
            if (_window != null)
                ClipboardService.SetSensitiveText(string.Join(Environment.NewLine,
                    _window.NetworkLogs.Select(entry => $"{entry.Time}  {entry.Message}")));
        }

        private void CopyNetworkUrl_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
            ViewModel.CopyNetworkUrl();

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool useDesktopLayout = ResponsiveLayoutDecisions.UseDesktopPage(e.NewSize.Width);
            RootLayout.Padding = new Thickness(useDesktopLayout ? 24 : 16);
            TopCardsGrid.RowSpacing = useDesktopLayout ? 0 : 16;
            TopCardsGrid.ColumnSpacing = useDesktopLayout ? 16 : 0;
            TopCardsColumn2.Width = useDesktopLayout
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(0);
            Grid.SetRow(AddressesCard, useDesktopLayout ? 0 : 1);
            Grid.SetColumn(AddressesCard, useDesktopLayout ? 1 : 0);
        }
    }
}
