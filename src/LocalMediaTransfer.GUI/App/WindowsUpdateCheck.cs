using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using LocalMediaTransfer.GUI.Services;
using Microsoft.UI.Xaml;

namespace LocalMediaTransfer.GUI.AppServices;

internal static class WindowsUpdateCheck
{
    private static readonly Uri ReleasePage = new("https://github.com/RonPiece/LocalMediaTransfer/releases/latest");
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(8) };

    internal static async Task ShowAsync(XamlRoot root)
    {
        string message;
        bool available = false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://api.github.com/repos/RonPiece/LocalMediaTransfer/releases/latest");
            request.Headers.UserAgent.ParseAdd("LocalMediaTransfer-Windows");
            using var response = await Client.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NotFound)
                message = "GitHub has no published stable release to compare.";
            else
            {
                response.EnsureSuccessStatusCode();
                using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                string tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
                var installed = typeof(WindowsUpdateCheck).Assembly.GetName().Version;
                if (!Version.TryParse(tag.TrimStart('v'), out var latest) || installed is null)
                    throw new FormatException("Unsupported release tag.");
                var local = new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build));
                available = latest > local;
                message = $"Installed version {local}. Latest stable release {latest}.";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            FormatException or JsonException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException)
        {
            message = "Could not check GitHub for updates. Try again when you’re online.";
        }

        if (ApplicationEnvironment.Current.IsTest)
            message += "\nTEST builds are shared separately.";
        if (!available)
        {
            await DialogService.ShowMessageAsync(root, "Check for updates", message, "Close");
            return;
        }
        if (await DialogService.ConfirmAsync(root, "New stable release available", message,
                "View release", "Close"))
            await Windows.System.Launcher.LaunchUriAsync(ReleasePage);
    }
}
