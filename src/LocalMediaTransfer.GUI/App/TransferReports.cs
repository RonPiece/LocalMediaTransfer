using System;
using System.IO;
using static LocalMediaTransfer.GUI.AppServices.TransferReport;
using System.Threading.Tasks;
using LocalMediaTransfer.GUI.Services;

namespace LocalMediaTransfer.GUI.AppServices;

internal static class TransferReports
{
    internal static System.Collections.ObjectModel.ObservableCollection<string> Recent { get; } = new();
    internal static string DirectoryPath => Path.Combine(ApplicationEnvironment.Current.DataRoot, "Reports");
    internal static async Task<bool> SaveAsync(bool incoming, string outcome,
        Counts? counts, long? bytes, TransferTiming? timing, string? errorCode = null, long? acknowledgedBytes = null)
    {
        var now = DateTimeOffset.UtcNow;
        var direction = incoming ? "received" : "sent";
        string label = incoming ? "Incoming" : "Outgoing";
        string size = bytes.HasValue ? $"  ·  {FormatSize(bytes.Value)}" : "";
        string files = counts == null ? "" : $"  ·  {counts.Completed:N0} completed  ·  {counts.Skipped:N0} skipped";
        Recent.Insert(0, $"{now.ToLocalTime():t}  ·  {label}  ·  {outcome}{size}{files}" +
            (timing == null ? "" : "\n" + Format(timing)));
        if (Recent.Count > 3) Recent.RemoveAt(3);
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(DirectoryPath);
                string path = Path.Combine(DirectoryPath, $"{now:yyyyMMdd-HHmmssfff}-{direction}-{Guid.NewGuid():N}.json");
                File.WriteAllText(path, Serialize(now, direction, outcome, counts, bytes, timing, errorCode, acknowledgedBytes));
            });
            return true;
        }
        catch (Exception ex)
        {
            App.LogDiagnostic("Transfer report", ex.GetType().Name);
            return false;
        }
    }

    internal static bool Open()
    {
        try { Directory.CreateDirectory(DirectoryPath); return ShellLauncherService.TryOpenFolder(DirectoryPath); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
