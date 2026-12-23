using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
            DispatcherQueue.TryEnqueue(() => ViewModel.ApplyTransferHistory(sessions));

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

        public sealed record ReportRow(string Title, string Detail, string Path);
        private int _page, _load;
        private const int PageSize = 20;
        private void ResetReports() => ReadReports(0);
        private void Newer_Click(object sender, RoutedEventArgs e) => ReadReports(Math.Max(0, _page - 1));
        private void Older_Click(object sender, RoutedEventArgs e) => ReadReports(_page + 1);

        private static ReportRow ReadRow(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length > 8388608) throw new InvalidDataException();
                using var json = JsonDocument.Parse(stream);
                var summary = json.RootElement.GetProperty("summary");
                string direction = summary.GetProperty("direction").GetString() == "sent" ? "Sent" : "Received";
                var completed = summary.GetProperty("completedUtc").GetDateTimeOffset().ToLocalTime();
                string title = $"{completed:g}  ·  {direction}  ·  {summary.GetProperty("outcome").GetString()}";
                string counts = "";
                if (summary.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
                    counts = $"{files.GetProperty("completed").GetInt32():N0} completed  ·  {files.GetProperty("skipped").GetInt32():N0} skipped  ·  ";
                return new(title, $"{counts}{summary.GetProperty("size").GetString() ?? "Size unavailable"}  ·  {summary.GetProperty("durationAndSpeed").GetString()}", path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                JsonException or InvalidOperationException or FormatException or System.Collections.Generic.KeyNotFoundException)
            {
                return new("Report unavailable", "Select to locate this report in Explorer.", path);
            }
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
                    return (index, total: files.Length, rows: files.Skip(index * PageSize).Take(PageSize).Select(ReadRow).ToArray());
                });
                if (_load != version) return;
                _page = result.index;
                WindowsActivity.ItemsSource = result.rows;
                ReportHint.Text = result.total == 0 ? "Completed Windows transfers will appear here." :
                    $"{_page * PageSize + 1}–{_page * PageSize + result.rows.Length} of {result.total}  ·  Select a transfer to locate its JSON report";
                Newer.Visibility = _page > 0 ? Visibility.Visible : Visibility.Collapsed;
                Older.Visibility = (_page + 1) * PageSize < result.total ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_load == version) ReportHint.Text = "Could not read the reports folder.";
            }
        }

        private async void Report_Click(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not ReportRow row) return;
            try
            {
                if (File.Exists(row.Path))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + row.Path + "\"");
                    return;
                }
            }
            catch (System.ComponentModel.Win32Exception) { }
            ResetReports();
            await DialogService.ShowMessageAsync(XamlRoot, "Report unavailable", "Check the reports folder and try again.");
        }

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
                    "Remove receiver history only. Received files and Windows JSON reports will be kept.",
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
