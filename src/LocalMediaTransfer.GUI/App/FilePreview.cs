using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace LocalMediaTransfer.GUI.AppServices;

public sealed record TransferRow(string Name, string StateText, string? LocalPath = null,
    string FileId = "", string SizeText = "")
{
    public override string ToString() => $"{Name}, {StateText}";

    public static TransferRow Received(string name, string status, string? folder)
    {
        // Remote names must never select a different directory or alternate stream.
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(name) || name.Contains('\uFFFD') ||
            name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.TrimEnd(' ', '.') != name)
            return new(name, status);
        return new(name, status, Path.Combine(folder, name));
    }
}

public sealed class FilePreview : Grid
{
    private static readonly SemaphoreSlim Slots = new(4);
    private readonly FontIcon _icon = new() { FontSize = 22 };
    private readonly Image _zip = new()
    {
        Source = new SvgImageSource(new Uri("ms-appx:///Assets/Devices/archive.svg")), Width = 21, Height = 21,
        VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0,3,0,0)
    };
    private readonly TextBlock _archive = new()
    {
        FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private int _generation;
    private bool _active;

    public FilePreview()
    {
        Width = Height = 42;
        CornerRadius = new CornerRadius(6);
        Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"];
        Children.Add(_icon);
        Children.Add(_zip);
        Children.Add(_archive);
        Children.Add(_image);
        Loaded += (_, _) => { _active = true; Refresh(); };
        Unloaded += (_, _) => { _active = false; };
        DataContextChanged += (_, _) => { if (_active) Refresh(); };
    }

    private async void Refresh()
    {
        int generation = ++_generation;
        _image.Source = null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_image, "");
        _icon.Visibility = Visibility.Visible;
        _zip.Visibility = _archive.Visibility = Visibility.Collapsed;
        if (DataContext is not TransferRow row) return;
        string extension = Path.GetExtension(row.Name).ToLowerInvariant();
        string glyph = extension switch
        {
            ".jpg" or ".jpeg" or ".png" or ".heic" or ".gif" or ".webp" or ".bmp" or ".avif" or ".tif" or ".tiff" => "\uEB9F",
            ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" or ".m4v" or ".wmv" => "\uE714",
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "",
            ".mp3" or ".wav" or ".flac" or ".m4a" => "\uE8D6",
            ".pdf" => "\uEA90",
            _ => "\uE8A5"
        };
        if (glyph.Length == 0)
        {
            _icon.Visibility = Visibility.Collapsed;
            _archive.Text = extension[1..].ToUpperInvariant();
            _zip.Visibility = _archive.Visibility = Visibility.Visible;
        }
        _icon.Glyph = glyph;
        ToolTipService.SetToolTip(this, row.Name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_icon, "Type icon");
        if (row.LocalPath is not { } path || glyph is not ("\uEB9F" or "\uE714")) return;
        await Slots.WaitAsync();
        try
        {
            if (generation != _generation || !_active) return;
            var bitmap = new BitmapImage { DecodePixelWidth = 96 };
            if (glyph == "\uEB9F")
            {
                using var stream = await System.Threading.Tasks.Task.Run(() =>
                    File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                if (generation != _generation || !_active) return;
                using var random = stream.AsRandomAccessStream();
                await bitmap.SetSourceAsync(random);
            }
            else
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                using var thumb = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 96,
                    ThumbnailOptions.UseCurrentScale);
                if (thumb?.Type != ThumbnailType.Image || generation != _generation) return;
                await bitmap.SetSourceAsync(thumb);
            }
            if (generation != _generation) return;
            _image.Source = bitmap;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_image, "Loaded thumbnail");
            _icon.Visibility = Visibility.Collapsed;
        }
        catch (Exception) { /* Missing file or unsupported codec. Keep the file icon. */ }
        finally { Slots.Release(); }
    }

    internal static void AttachReveal(ListView list)
    {
        list.ContainerContentChanging += (_, args) =>
        {
            var container = args.ItemContainer;
            container.ContextFlyout = null;
            if (args.InRecycleQueue || args.Item is not TransferRow { LocalPath: { } path }) return;
            var menu = new MenuFlyout();
            var reveal = new MenuFlyoutItem { Text = "Show in File Explorer", Icon = new SymbolIcon(Symbol.Folder) };
            reveal.Click += (_, _) =>
            {
                try
                {
                    if (File.Exists(path))
                    {
                        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                        start.Arguments = "/select,\"" + path + "\"";
                        Process.Start(start)?.Dispose();
                        return;
                    }
                }
                catch (Exception) { }
                reveal.Text = "File unavailable";
                reveal.IsEnabled = false;
            };
            menu.Items.Add(reveal);
            container.ContextFlyout = menu;
        };
    }
}
