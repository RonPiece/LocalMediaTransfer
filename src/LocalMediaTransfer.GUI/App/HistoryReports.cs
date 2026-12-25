using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using LocalMediaTransfer.GUI.Models;
using LocalMediaTransfer.GUI.Services;

namespace LocalMediaTransfer.GUI.AppServices;

internal static class HistoryReports
{
    // Keep reports in place for Explorer and support. Snapshot names so a concurrent
    // new report is never hidden by an earlier confirmation, even after clock changes.
    private static string IndexPath(string folder) => Path.Combine(folder, ".cleared-windows");

    internal static string[] VisibleWindows(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var index = IndexPath(folder);
        var files = Directory.GetFiles(folder, "*.json");
        if (!File.Exists(index)) return files;
        var hidden = File.ReadLines(index).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return files.Where(path => !hidden.Contains(Path.GetFileName(path))).ToArray();
    }

    internal static void HideWindows(string folder, string[] snapshot)
    {
        if (snapshot.Length == 0) return;
        var index = IndexPath(folder);
        var hidden = File.Exists(index) ? File.ReadLines(index).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in snapshot) hidden.Add(Path.GetFileName(path));
        string temp = index + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllLines(temp, hidden);
            File.Move(temp, index, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static TransferHistoryItem ReadWindows(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 8388608) throw new InvalidDataException();
            using var json = JsonDocument.Parse(stream);
            var summary = json.RootElement.GetProperty("summary");
            var direction = summary.GetProperty("direction").GetString() switch
            {
                "sent" => "Sent", "received" => "Received", _ => throw new InvalidDataException()
            };
            string outcome = summary.GetProperty("outcome").GetString() ?? "";
            string counts = outcome;
            if (summary.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
            {
                int canceled = files.TryGetProperty("canceled", out var canceledCount) ? canceledCount.GetInt32() : 0;
                counts = $"{files.GetProperty("completed").GetInt32():N0} completed · {files.GetProperty("skipped").GetInt32():N0} skipped · {files.GetProperty("failed").GetInt32():N0} failed";
                if (canceled > 0) counts += $" · {canceled:N0} canceled";
            }
            string duration = "", average = "—", peak = "";
            if (json.RootElement.TryGetProperty("diagnostics", out var diagnostics) &&
                diagnostics.TryGetProperty("timing", out var timing) && timing.ValueKind == JsonValueKind.Object)
            {
                var time = TimeSpan.FromMilliseconds(timing.GetProperty("elapsedMs").GetInt64());
                duration = $"Duration {(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
                average = $"Average {timing.GetProperty("averageMBps").GetDouble():N1} MB/s";
                peak = $"Peak {timing.GetProperty("peakMBps").GetDouble():N1} MB/s";
            }
            else if (summary.TryGetProperty("durationAndSpeed", out var fallback))
                duration = fallback.GetString() ?? "";
            return new()
            {
                Title = $"{direction} · {outcome}", Outcome = counts == outcome ? "" : counts,
                ContentBreakdown = duration, UploadedSize = summary.GetProperty("size").GetString() ?? "—",
                AverageSpeed = average, PeakSpeed = peak,
                Time = summary.GetProperty("completedUtc").GetDateTimeOffset().ToLocalTime().ToString("g"),
                ReportPath = path
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or InvalidOperationException or FormatException or OverflowException or System.Collections.Generic.KeyNotFoundException)
        {
            return new() { Title = "Report unavailable", Outcome = "Missing or unreadable JSON" };
        }
    }

    internal static string MobileJson(TransferHistoryData session)
    {
        var completed = DateTimeOffset.FromUnixTimeMilliseconds(session.CompletedAt);
        return JsonSerializer.Serialize(new
        {
            summary = new
            {
                direction = "received", completedUtc = completed,
                outcome = session.CompletionStatus ?? "unknown",
                selectedSize = TransferReport.FormatSize(session.SelectedBytes), retryCount = session.Retries,
                files = new { completed = session.UploadedFiles, skipped = session.SkippedFiles, failed = session.FailedFiles },
                completedBytes = session.UploadedBytes, size = TransferReport.FormatSize(session.UploadedBytes),
                durationAndSpeed = TransferReport.Format(new(session.TotalDurationMs, session.AverageSpeedMBps, session.PeakSpeedMBps))
            },
            diagnostics = new
            {
                schemaVersion = 3, source = "Receiver history", transport = "Mobile or browser",
                exportedUtc = DateTimeOffset.UtcNow, exporterVersion = typeof(HistoryReports).Assembly.GetName().Version?.ToString(),
                timingSource = "client", rateUnit = "decimal MB/s", durationUnit = "milliseconds",
                session.CheckDurationMs, session.UploadDurationMs, session.Retries, session.SelectedAssets,
                session.ExpandedFiles, session.AvoidedBytes, session.FinalizationDuplicateBytes,
                fileDetailsAvailable = false, environment = ApplicationEnvironment.Current.Name,
                correlation = TransferReport.Correlate(session.SessionId),
                session.SelectedFiles, session.SelectedBytes, session.SelectedMediaFiles, session.SelectedMediaBytes,
                session.AdditionalComponentsFiles, session.AdditionalComponentsBytes, session.SkippedBytes,
                timing = new TransferTiming(session.TotalDurationMs, session.AverageSpeedMBps, session.PeakSpeedMBps)
            }
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true });
    }

    internal static string ExportMobile(TransferHistoryData session, string reports)
    {
        string folder = Path.Combine(reports, "Mobile");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"{session.CompletedAt}-{TransferReport.Correlate(session.SessionId)}-v3.json");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, MobileJson(session));
            // Reuse an existing export without replacing a user's edits.
            try { File.Move(temp, path); }
            catch (IOException) when (File.Exists(path)) { }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return path;
    }
}
