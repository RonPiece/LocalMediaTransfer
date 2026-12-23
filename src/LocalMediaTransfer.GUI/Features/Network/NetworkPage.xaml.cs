using System.Collections.ObjectModel;
using LocalMediaTransfer.GUI.AppServices;
using LocalMediaTransfer.GUI.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LocalMediaTransfer.GUI.Features.Network
{
    /// <summary>
    /// Network page showing network details and connection log.
    /// </summary>
    public sealed partial class NetworkPage : Page
    {
        public ObservableCollection<LogEntry> LogEntries => (App.MainWindow as MainWindow)?.NetworkLogs ?? new();
        public NetworkViewModel ViewModel { get; } = new();

        public NetworkPage()
        {
            InitializeComponent();
            DataContext = ViewModel;
            ConnectionLog.ItemsSource = LogEntries;
            Loaded += (_, _) =>
            {
                if (App.MainWindow is not MainWindow window) return;
                window.ReceiverChanged += RefreshNetwork;
                RefreshNetwork();
            };
            Unloaded += (_, _) =>
            {
                if (App.MainWindow is MainWindow window) window.ReceiverChanged -= RefreshNetwork;
            };
        }

        private void RefreshNetwork()
        {
            if (App.MainWindow is not MainWindow window) return;
            ViewModel.Refresh(window.ServerManager);
            CopyNetworkUrlBtn.IsEnabled = window.ReceiverOperation == null &&
                window.ReceiverStatus == AppShellStatusKind.Running;
        }

        private void CopyNetworkUrl_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
            ViewModel.CopyNetworkUrl();

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool useDesktopLayout = ResponsiveLayoutDecisions.UseDesktopPage(e.NewSize.Width);
            RootLayout.Padding = new Thickness(useDesktopLayout ? 24 : 16);
            TopCardsColumn2.Width = useDesktopLayout
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(0);
            Grid.SetRow(AddressesCard, useDesktopLayout ? 0 : 1);
            Grid.SetColumn(AddressesCard, useDesktopLayout ? 1 : 0);
        }
    }
}
