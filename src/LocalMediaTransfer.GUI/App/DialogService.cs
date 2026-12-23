using System;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
    }
}
