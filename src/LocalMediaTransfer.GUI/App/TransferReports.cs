using System;
using System.IO;
using static LocalMediaTransfer.GUI.AppServices.TransferReport;
using System.Threading.Tasks;
using LocalMediaTransfer.GUI.Services;

namespace LocalMediaTransfer.GUI.AppServices;

internal static class TransferReports
{
    internal static event Action? Saved;
    internal static string DirectoryPath => Path.Combine(ApplicationEnvironment.Current.DataRoot, "Reports");
    internal static async Task<bool> SaveAsync(bool incoming, string outcome,
        Counts? counts, long? bytes, TransferTiming? timing, string? errorCode = null, long? acknowledgedBytes = null, Context? context = null)
    {
        var now = DateTimeOffset.UtcNow;
        var direction = incoming ? "received" : "sent";
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(DirectoryPath);
                string path = Path.Combine(DirectoryPath, $"{now:yyyyMMdd-HHmmssfff}-{direction}-{Guid.NewGuid():N}.json");
                string pending = path + ".tmp";
                try
                {
                    File.WriteAllText(pending, Serialize(now, direction, outcome, counts, bytes, timing, errorCode, acknowledgedBytes, context));
                    File.Move(pending, path);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
            });
            Saved?.Invoke();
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
