using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LocalMediaTransfer.GUI.AppServices;
using LocalMediaTransfer.GUI.Features.Send;
using LocalMediaTransfer.WindowsClient;
using Microsoft.UI.Xaml.Controls;

namespace LocalMediaTransfer.GUI;

public sealed partial class MainWindow
{
    internal SendPage? SenderPage { get; set; }
    internal bool Unpairing { get; private set; }
    internal void ManageDevices() => NavView.SelectedItem = NavView.MenuItems.OfType<NavigationViewItem>()
        .First(item => item.Tag as string == "Security");

    internal async Task<string?> UnpairAsync(TrustedReceiverStore store, TrustedReceiver receiver)
    {
        if (Unpairing || TransferBusy || SenderPage?.BusyForUnpair == true)
            return "Wait for the current operation before unpairing.";
        Unpairing = true;
        try
        {
            if (!await DialogService.ConfirmAsync(Content.XamlRoot, "Unpair saved receiver?",
                $"Remove the outgoing pairing with {receiver.Name}? Files and incoming permissions are unchanged.",
                "Unpair", "Cancel", ContentDialogButton.Close)) return null;
            if (TransferBusy || SenderPage?.BusyForUnpair == true) return "Pairing kept during an active operation.";
            string message;
            try
            {
                bool revoked = await new PairingClient().UnpairAsync(receiver, CancellationToken.None);
                message = revoked ? "Outgoing pairing removed on both PCs." : "The receiver no longer trusted this PC. Saved destination removed.";
            }
            catch (System.Exception)
            {
                if (!await DialogService.ConfirmAsync(Content.XamlRoot, "Receiver could not confirm removal",
                    "The other PC may still trust this computer. Remove only the saved destination on this PC?",
                    "Forget locally", "Keep pairing", ContentDialogButton.Close)) return null;
                message = "Removed locally. Check trusted senders on the other PC.";
            }
            if (store.Load().Any(item => item.ServerId == receiver.ServerId && item.Credential != receiver.Credential))
                return "Pairing changed. Refresh the device list and try again.";
            store.Forget(receiver.ServerId);
            SenderPage?.Unpaired(receiver.ServerId);
            return message;
        }
        finally { Unpairing = false; }
    }
}
