using System;
using System.Text.Json;
using LocalMediaTransfer.GUI.Services;

namespace LocalMediaTransfer.GUI.AppServices;

internal static class TransferReport
{
    internal sealed record Counts(int Completed, int Skipped, int Failed, int Canceled = 0);

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1_000_000_000_000 => $"{bytes / 1_000_000_000_000d:N2} TB",
        >= 1_000_000_000 => $"{bytes / 1_000_000_000d:N2} GB",
        >= 1_000_000 => $"{bytes / 1_000_000d:N2} MB",
        >= 1_000 => $"{bytes / 1_000d:N1} KB",
        _ => $"{bytes:N0} B"
    };

    internal static string Format(TransferTiming? timing)
    {
        if (timing == null) return "Transfer timing unavailable";
        var duration = TimeSpan.FromMilliseconds(timing.ElapsedMs);
        return $"Duration {(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}.{duration.Milliseconds:000}" +
            $"  ·  Average {timing.AverageMBps:N1} MB/s  ·  Peak {timing.PeakMBps:N1} MB/s";
    }

    internal static string Serialize(DateTimeOffset now, string direction, string outcome,
        Counts? counts, long? bytes, TransferTiming? timing, string? errorCode, long? acknowledgedBytes)
    {
        var report = new
        {
            summary = new { direction, outcome, completedUtc = now, files = counts, completedBytes = bytes,
                size = bytes.HasValue ? FormatSize(bytes.Value) : null, durationAndSpeed = Format(timing) },
            diagnostics = new { schemaVersion = 1, environment = ApplicationEnvironment.Current.Name,
                appVersion = typeof(TransferReport).Assembly.GetName().Version?.ToString(),
                transport = "Windows", acknowledgedBytes, timing, errorCode, timingSource = timing == null ? null : "sender",
                rateUnit = "decimal MB/s", durationUnit = "milliseconds" }
        };
        return JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true
        });
    }
}
