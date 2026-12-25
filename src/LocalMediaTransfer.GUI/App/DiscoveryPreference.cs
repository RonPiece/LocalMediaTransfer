using System;
using System.Threading.Tasks;
using LocalMediaTransfer.GUI.AppServices;
using LocalMediaTransfer.GUI.Features.Settings;
using LocalMediaTransfer.GUI.Services;

namespace LocalMediaTransfer.GUI;

public sealed partial class MainWindow
{
    private bool _changingDiscovery;
    internal event Action? DiscoveryChanged;

    internal async Task ChangeDiscoveryAsync(bool requested)
    {
        if (_changingDiscovery) return;
        bool previous = AppSettingsService.NearbyDesktopDiscovery;
        if (requested == previous) return;
        _changingDiscovery = true;
        try
        {
            var decision = SettingsToggleDecisions.ForNearbyDiscovery(requested);
            int port = ApplicationEnvironment.Current.DiscoveryPort;
            if (decision.RequiresConfirmation && !await DialogService.ConfirmAsync(Content.XamlRoot,
                decision.ConfirmationTitle,
                $"Nearby Windows PCs and phones can find this PC on the local network using UDP port {port}. Discovery shares no credentials. New connections still need pairing.",
                "Enable discovery", "Keep disabled")) return;

            AppSettingsService.NearbyDesktopDiscovery = requested;
            var result = await PipeClient.SetDiscoveryEnabledAcknowledgedAsync(requested);
            if (!result.Success)
            {
                AppSettingsService.NearbyDesktopDiscovery = previous;
                await DialogService.ShowMessageAsync(Content.XamlRoot, "Discovery setting was not changed", result.Error);
                return;
            }
            AddNetworkLog(requested ? $"Nearby desktop discovery enabled on UDP port {port}." : decision.DisabledLogMessage);
        }
        catch (Exception ex)
        {
            try { AppSettingsService.NearbyDesktopDiscovery = previous; }
            catch (Exception error) { App.LogDiagnostic("Discovery", "Could not restore preference.", error); }
            App.LogDiagnostic("Discovery", "Discovery update failed.", ex);
            await DialogService.ShowMessageAsync(Content.XamlRoot, "Discovery setting was not changed",
                "Check that the receiver is running and try again.");
        }
        finally
        {
            _changingDiscovery = false;
            DiscoveryChanged?.Invoke();
        }
    }
}
