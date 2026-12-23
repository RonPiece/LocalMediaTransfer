using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LocalMediaTransfer.GUI.AppServices;

internal static class TransferResultDialog
{
    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1_000_000_000_000 => $"{bytes / 1_000_000_000_000d:N2} TB",
        >= 1_000_000_000 => $"{bytes / 1_000_000_000d:N2} GB",
        >= 1_000_000 => $"{bytes / 1_000_000d:N2} MB",
        >= 1_000 => $"{bytes / 1_000d:N1} KB",
        _ => $"{bytes:N0} B"
    };

    internal static Expander FileDetails(IReadOnlyList<TransferRow> rows, string label)
    {
        var list = new ListView
        {
            ItemsSource = rows,
            ItemTemplate = (DataTemplate)Application.Current.Resources["TransferRowTemplate"],
            SelectionMode = ListViewSelectionMode.None,
            MaxHeight = 232
        };
        FilePreview.AttachReveal(list);
        ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Disabled);
        return new Expander { IsExpanded = true, Header = label, Content = list, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    internal sealed record Counts(int Completed, int Skipped, int Failed, int Canceled = 0);

    private static Grid SummaryCards(Counts counts, bool incoming)
    {
        var grid = new Grid { ColumnSpacing = 6 };
        void Add(string label, int count, string color)
        {
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock { Text = count.ToString("N0"), FontSize = 22,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                    count == 0 ? "TextFillColorSecondaryBrush" : color] });
            panel.Children.Add(new TextBlock { Text = label, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var card = new Border { Child = panel, Padding = new Thickness(8), CornerRadius = new CornerRadius(6),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"] };
            Grid.SetColumn(card, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(card);
        }
        Add(incoming ? "Received" : "Sent", counts.Completed, "SystemFillColorSuccessBrush");
        Add("Skipped", counts.Skipped, "TextFillColorPrimaryBrush");
        Add(incoming ? "Not received" : "Failed", counts.Failed, "SystemFillColorCriticalBrush");
        if (counts.Canceled > 0) Add("Canceled", counts.Canceled, "TextFillColorPrimaryBrush");
        return grid;
    }

    internal static async Task ShowAsync(XamlRoot root, string title, string summary,
        IEnumerable<TransferRow> details, string? uploadFolder = null, Counts? counts = null, bool incoming = false)
    {
        var rows = details.ToArray();
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap });
        if (counts != null) content.Children.Add(SummaryCards(counts, incoming));
        if (rows.Length > 0)
            content.Children.Add(FileDetails(rows, $"File details ({rows.Length:N0})"));
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = content,
            PrimaryButtonText = uploadFolder is null ? "" : "Open receiving folder",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close
        };
        if (await DialogService.ShowAsync(dialog) == ContentDialogResult.Primary &&
            uploadFolder is not null && !ShellLauncherService.TryOpenFolder(uploadFolder))
            await DialogService.ShowMessageAsync(root, "Folder could not be opened", uploadFolder);
    }
}
