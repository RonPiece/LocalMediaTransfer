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

    internal static Expander FileDetails(IReadOnlyList<string> rows, string label)
    {
        var list = new ListView
        {
            ItemsSource = rows,
            SelectionMode = ListViewSelectionMode.None,
            MaxHeight = 232
        };
        ScrollViewer.SetHorizontalScrollMode(list, ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        return new Expander { Header = label, Content = list, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    internal static async Task ShowAsync(XamlRoot root, string title, string summary,
        IEnumerable<string> details, string? uploadFolder = null)
    {
        var rows = details.ToArray();
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap });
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
