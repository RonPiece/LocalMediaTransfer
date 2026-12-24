using System;
using System.IO;
using System.Linq;
using LocalMediaTransfer.GUI.Models;
using System.Threading.Tasks;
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
            HistoryTabs.SelectionChanged += (_, _) => RenderHistory();
            RenderHistory();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (e.Parameter is not MainWindow mainWindow)
            {
                return;
            }

            _mainWindow = mainWindow;
            mainWindow.OutgoingChanged += UpdateOutgoing;
            TransferReports.Saved += ResetReports;
            UpdateOutgoing();
            ResetReports();
            _pipeClient = mainWindow.PipeClient;
            _pipeClient.MetricsReceived += OnMetricsReceived;
            _pipeClient.TransferHistoryReceived += OnTransferHistoryReceived;
            _pipeClient.ConnectionChanged += OnConnectionChanged;
            if (_pipeClient.IsConnected && _pipeClient.LatestMetrics is { } snapshot)
                ApplySnapshot(snapshot);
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

            ++_load;
            if (_mainWindow != null) _mainWindow.OutgoingChanged -= UpdateOutgoing;
            TransferReports.Saved -= ResetReports;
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
                ApplySnapshot(snapshot));

        private void OnConnectionChanged(bool connected)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (connected) _pipeClient?.RequestTransferHistory();
                else
                {
                    MetricsGrid.Visibility = IncomingGraph.Visibility = Visibility.Collapsed;
                    ViewModel.ClearLiveSpeed();
                }
            });
        }

        private void OnTransferHistoryReceived(
            System.Collections.Generic.IReadOnlyList<TransferHistoryData> sessions) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                ViewModel.ApplyTransferHistory(sessions);
                if (MobileSelected) RenderHistory();
            });

        private void ApplySnapshot(MetricsSnapshot snapshot)
        {
            ViewModel.ApplyMetrics(snapshot.Metrics, snapshot.ReceivedAt);
            MetricsGrid.Visibility = IncomingGraph.Visibility = snapshot.Metrics.IsActive && _pipeClient?.IsConnected == true
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateOutgoing()
        {
            if (_mainWindow == null) return;
            OutgoingCard.Visibility = _mainWindow.IsNativeTransferActive ? Visibility.Visible : Visibility.Collapsed;
            OutgoingLabel.Text = _mainWindow.OutgoingText;
            OutgoingProgress.IsIndeterminate = _mainWindow.OutgoingIndeterminate;
            OutgoingProgress.Value = _mainWindow.OutgoingPercent;
        }

        private bool MobileSelected => HistoryTabs.SelectedItem == MobileTab;
        private TransferHistoryItem[] _windows = [];
        private string _windowsHint = "Loading Windows reports…";
        private int _total;
        private int _page, _load;
        private const int PageSize = 20;
        private void ResetReports() => ReadReports(0);
        private void Newer_Click(object sender, RoutedEventArgs e) => ReadReports(Math.Max(0, _page - 1));
        private void Older_Click(object sender, RoutedEventArgs e) => ReadReports(_page + 1);

        private void RenderHistory()
        {
            bool mobile = MobileSelected;
            RecentTransfersList.ItemsSource = mobile ? ViewModel.RecentTransfers : _windows;
            ReportHint.Text = mobile ? "Phone and browser sessions · Report exports the saved session as JSON." : _windowsHint;
            ClearHistoryButton.Visibility = mobile ? Visibility.Visible : Visibility.Collapsed;
            Newer.Visibility = !mobile && _page > 0 ? Visibility.Visible : Visibility.Collapsed;
            Older.Visibility = !mobile && (_page + 1) * PageSize < _total ? Visibility.Visible : Visibility.Collapsed;
            RecentTransfersEmptyText.Text = mobile ? "No mobile transfers to show." : "No Windows transfers to show.";
            UpdateHistoryEmptyState();
        }

        private async void ReadReports(int page)
        {
            int version = ++_load;
            try
            {
                var result = await Task.Run(() =>
                {
                    var folder = TransferReports.DirectoryPath;
                    string[] files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : [];
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    Array.Reverse(files);
                    int index = Math.Min(page, Math.Max(0, (files.Length - 1) / PageSize));
                    return (index, total: files.Length, rows: files.Skip(index * PageSize).Take(PageSize).Select(HistoryReports.ReadWindows).ToArray());
                });
                if (_load != version) return;
                _page = result.index;
                _windows = result.rows;
                _total = result.total;
                _windowsHint = result.total == 0 ? "Sent and received files between Windows PCs" :
                    $"{_page * PageSize + 1}–{_page * PageSize + result.rows.Length} of {_total}  ·  Report locates the original JSON in Explorer.";
                if (!MobileSelected) RenderHistory();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_load != version) return;
                _windows = [];
                _page = _total = 0;
                _windowsHint = "Could not read the reports folder.";
                if (!MobileSelected) RenderHistory();
            }
        }

        private static void Highlight(object sender, bool active)
        {
            if (sender is not Border row) return;
            row.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[active ? "LmtTint" : "LmtCard"];
            row.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[active ? "LmtAccent" : "LmtStroke"];
        }

        private void Row_Entered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => Highlight(sender, true);
        private void Row_Exited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => Highlight(sender, false);
        private void Row_Unloaded(object sender, RoutedEventArgs e) => Highlight(sender, false);

        private Button? _hovered;
        private void Report_Entered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (sender is not Button { IsEnabled: true } button) return;
            _hovered = button;
            ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
        }

        private void ClearReportCursor(object sender)
        {
            if (!ReferenceEquals(sender, _hovered)) return;
            ProtectedCursor = null;
            _hovered = null;
        }

        private void Report_Exited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => ClearReportCursor(sender);
        private void Report_Unloaded(object sender, RoutedEventArgs e) => ClearReportCursor(sender);

        private async void Report_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: TransferHistoryItem row } || !row.HasReport) return;
            try
            {
                var path = row.MobileSession is { } session
                    ? await Task.Run(() => HistoryReports.ExportMobile(session, TransferReports.DirectoryPath))
                    : row.ReportPath;
                if (File.Exists(path))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    return;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or
                UnauthorizedAccessException or ArgumentException or OverflowException) { }
            if (row.MobileSession == null) ReadReports(_page);
            if (XamlRoot is { } root)
                await DialogService.ShowMessageAsync(root, "Report unavailable", "Check the reports folder and try again.");
        }

        private async void Reports_Click(object sender, RoutedEventArgs e)
        {
            if (!TransferReports.Open())
                await DialogService.ShowMessageAsync(XamlRoot, "Reports unavailable", "Check folder permissions.");
        }

        private async void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            if (!MobileSelected || _pipeClient == null || _mainWindow == null)
            {
                return;
            }

            if (!await DialogService.ConfirmAsync(
                    XamlRoot,
                    "Clear transfer history?",
                    "Remove phone and browser history. Received files and exported reports will be kept.",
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
                RenderHistory();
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

            RecentTitleGrid.RowSpacing = desktop ? 0 : 8;
            RecentTitleColumn2.Width = desktop ? GridLength.Auto : new GridLength(0);
            Grid.SetRow(ClearHistoryButton, desktop ? 0 : 1);
            Grid.SetColumn(ClearHistoryButton, desktop ? 1 : 0);
            ClearHistoryButton.HorizontalAlignment = desktop
                ? HorizontalAlignment.Right
                : HorizontalAlignment.Stretch;

            bool wideTable = ResponsiveLayoutDecisions.UseDesktopTransferTable(e.NewSize.Width);
            RecentTransfersHeader.Visibility = wideTable && RecentTransfersList.Items.Count > 0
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
            bool hasTransfers = RecentTransfersList.Items.Count > 0;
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
