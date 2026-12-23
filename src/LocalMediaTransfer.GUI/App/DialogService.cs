using System;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace LocalMediaTransfer.GUI.AppServices
{
    public static class DialogService
    {
        private static readonly ConditionalWeakTable<XamlRoot, SemaphoreSlim> DialogGates = new();

        public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
        {
            var gate = DialogGates.GetValue(dialog.XamlRoot, _ => new SemaphoreSlim(1));
            await gate.WaitAsync();
            try { return await dialog.ShowAsync(); }
            finally { gate.Release(); }
        }

        public static async Task<bool> ConfirmAsync(
            XamlRoot xamlRoot,
            string title,
            string content,
            string primaryButtonText,
            string closeButtonText,
            ContentDialogButton defaultButton = ContentDialogButton.Close)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = title,
                Content = content,
                PrimaryButtonText = primaryButtonText,
                CloseButtonText = closeButtonText,
                DefaultButton = defaultButton
            };

            return await ShowAsync(dialog) == ContentDialogResult.Primary;
        }

        public static async Task ShowMessageAsync(
            XamlRoot xamlRoot,
            string title,
            string content,
            string closeButtonText = "OK")
        {
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = title,
                Content = content,
                CloseButtonText = closeButtonText,
                DefaultButton = ContentDialogButton.Close
            };

            await ShowAsync(dialog);
        }

        public static async Task ShowPairingSuccessAsync(XamlRoot root, string deviceName)
        {
            var check = new FontIcon { Glyph = "\uE73E", FontSize = 24 };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            content.Children.Add(check);
            content.Children.Add(new TextBlock { Text = deviceName, TextWrapping = TextWrapping.Wrap });
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = "Windows pairing complete",
                Content = content,
                CloseButtonText = "Done",
                DefaultButton = ContentDialogButton.Close
            };
            if (new UISettings().AnimationsEnabled)
            {
                dialog.Opened += (_, _) =>
                {
                    var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(180)) };
                    Storyboard.SetTarget(fade, check);
                    Storyboard.SetTargetProperty(fade, "Opacity");
                    var storyboard = new Storyboard();
                    storyboard.Children.Add(fade);
                    storyboard.Begin();
                };
            }
            await ShowAsync(dialog);
        }
    }
}
