using System;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LocalMediaTransfer.GUI.AppServices;
using LocalMediaTransfer.GUI.Features.Dashboard;
using LocalMediaTransfer.GUI.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace LocalMediaTransfer.GUI.Features.Activity
{
    public sealed partial class ActivityPage : Page
    {
        private PipeClient? _pipeClient;
        private MainWindow? _mainWindow;
        private bool? _isWideTransferTable;
        private DispatcherQueueTimer? _graphTimer;

        public DashboardViewModel ViewModel { get; } = new();

        public ActivityPage()
        {
            InitializeComponent();
            DataContext = ViewModel;
            WindowsActivity.ItemsSource = TransferReports.Recent;
            ISeries[] series =
            [
                new LineSeries<ObservableValue>
                {
                    Values = ViewModel.SpeedValues,
                    Fill = new LiveChartsCore.SkiaSharpView.Painting.SolidColorPaint(
                        new SkiaSharp.SKColor(23, 122, 170, 55)),
                    Stroke = new LiveChartsCore.SkiaSharpView.Painting.SolidColorPaint(
                        new SkiaSharp.SKColor(23, 122, 170)) { StrokeThickness = 2 },
                    GeometrySize = 0,
                    LineSmoothness = 0.5
                }
            ];
            SpeedChart.Series = series;
            RecentTransfersList.ItemsSource = ViewModel.RecentTransfers;
            ViewModel.RecentTransfers.CollectionChanged += (_, _) => UpdateHistoryEmptyState();
            UpdateHistoryEmptyState();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is not MainWindow mainWindow)
            {
                return;
            }

            _mainWindow = mainWindow;
            _pipeClient = mainWindow.PipeClient;
            _pipeClient.MetricsReceived += OnMetricsReceived;
            _pipeClient.TransferHistoryReceived += OnTransferHistoryReceived;
            _pipeClient.ConnectionChanged += OnConnectionChanged;
            if (_pipeClient.LatestMetrics is { } snapshot)
                ViewModel.ApplyMetrics(snapshot.Metrics, snapshot.ReceivedAt);
            _pipeClient.RequestTransferHistory();
            _graphTimer = DispatcherQueue.CreateTimer();
            _graphTimer.Interval = TimeSpan.FromSeconds(1);
            _graphTimer.Tick += OnGraphTick;
            _graphTimer.Start();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (_pipeClient == null)
            {
                return;
            }

            _pipeClient.MetricsReceived -= OnMetricsReceived;
            _pipeClient.TransferHistoryReceived -= OnTransferHistoryReceived;
            _pipeClient.ConnectionChanged -= OnConnectionChanged;
            if (_graphTimer != null)
            {
                _graphTimer.Stop();
                _graphTimer.Tick -= OnGraphTick;
                _graphTimer = null;
            }
        }

        private void OnGraphTick(DispatcherQueueTimer sender, object args) =>
            ViewModel.SampleGraph(DateTimeOffset.UtcNow);

        private void OnMetricsReceived(MetricsSnapshot snapshot) =>
            DispatcherQueue.TryEnqueue(() =>
                ViewModel.ApplyMetrics(snapshot.Metrics, snapshot.ReceivedAt));

        private void OnConnectionChanged(bool connected)
        {
            if (!connected) DispatcherQueue.TryEnqueue(ViewModel.ClearLiveSpeed);
        }

        private void OnTransferHistoryReceived(
            System.Collections.Generic.IReadOnlyList<TransferHistoryData> sessions) =>
            DispatcherQueue.TryEnqueue(() => ViewModel.ApplyTransferHistory(sessions));

        private async void Reports_Click(object sender, RoutedEventArgs e)
        {
            if (!TransferReports.Open())
                await DialogService.ShowMessageAsync(XamlRoot, "Reports unavailable", "Check folder permissions.");
        }

        private async void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            if (_pipeClient == null || _mainWindow == null)
            {
                return;
            }

            if (!await DialogService.ConfirmAsync(
                    XamlRoot,
                    "Clear transfer history?",
                    "Saved transfer-session records will be removed. Received files will not be deleted.",
                    "Clear history",
                    "Cancel"))
            {
                return;
            }

            ClearHistoryButton.IsEnabled = false;
            try
            {
                PipeCommandAcknowledgement result =
                    await ViewModel.ClearTransferHistoryAsync(
                        _pipeClient,
                        message => _mainWindow.AddNetworkLog(message));
                if (!result.Success)
                {
                    await DialogService.ShowMessageAsync(
                        XamlRoot,
                        "History was not cleared",
                        result.Error);
                }
            }
            catch (Exception exception)
            {
                App.LogDiagnostic("Activity", "Clearing transfer history failed.", exception);
                await DialogService.ShowMessageAsync(
                    XamlRoot,
                    "History was not cleared",
                    "The receiver did not complete the request. Check that it is running and try again.");
            }
            finally
            {
                ClearHistoryButton.IsEnabled = ViewModel.RecentTransfers.Count > 0;
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool desktop = ResponsiveLayoutDecisions.UseDesktopPage(e.NewSize.Width);
            RootLayout.Padding = desktop
                ? new Thickness(20, 20, 20, 24)
                : new Thickness(16, 16, 16, 24);

            int columns = e.NewSize.Width >= 1020 ? 4 : e.NewSize.Width >= 550 ? 2 : 1;
            var equal = new GridLength(1, GridUnitType.Star);
            MetricsColumn1.Width = equal;
            MetricsColumn2.Width = columns >= 2 ? equal : new GridLength(0);
            MetricsColumn3.Width = MetricsColumn4.Width = columns == 4 ? equal : new GridLength(0);
            Place(SpeedCard, 0, 0);
            Place(FilesCard, 1 / columns, 1 % columns);
            Place(DurationCard, 2 / columns, 2 % columns);
            Place(TotalCard, 3 / columns, 3 % columns);

            RecentTitleColumn2.Width = desktop ? GridLength.Auto : new GridLength(0);
            Grid.SetRow(ClearHistoryButton, desktop ? 0 : 1);
            Grid.SetColumn(ClearHistoryButton, desktop ? 1 : 0);
            ClearHistoryButton.HorizontalAlignment = desktop
                ? HorizontalAlignment.Right
                : HorizontalAlignment.Stretch;

            bool wideTable = ResponsiveLayoutDecisions.UseDesktopTransferTable(e.NewSize.Width);
            RecentTransfersHeader.Visibility = wideTable && ViewModel.RecentTransfers.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
            if (_isWideTransferTable != wideTable)
            {
                RecentTransfersList.ItemTemplate = (DataTemplate)Resources[
                    wideTable ? "WideTransferItemTemplate" : "NarrowTransferItemTemplate"];
                _isWideTransferTable = wideTable;
            }
        }

        private void UpdateHistoryEmptyState()
        {
            bool hasTransfers = ViewModel.RecentTransfers.Count > 0;
            RecentTransfersEmptyText.Visibility = hasTransfers ? Visibility.Collapsed : Visibility.Visible;
            ClearHistoryButton.IsEnabled = hasTransfers;
            RecentTransfersHeader.Visibility = hasTransfers && _isWideTransferTable == true
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void Place(FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
        }
    }
}
