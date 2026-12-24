using System;
using System.Linq;
using System.Text.Json;
using LocalMediaTransfer.GUI.Services;

namespace LocalMediaTransfer.GUI.AppServices;

internal static class TransferReport
{
    internal sealed record Item(int Number, long Bytes, string State, string? ErrorCode = null, bool? Renamed = null,
        long? AcknowledgedBytes = null, int? Chunks = null, int? Retries = null, long? ElapsedMs = null,
        int? LastHttpStatus = null, string? DuplicateStage = null);
    internal sealed record Context(string? Correlation, string? LocalReceiver, bool? SkipExactDuplicates,
        Item[] Items, DateTimeOffset? RequestedUtc = null, int? ChunkBytes = null, int? ParallelFiles = null,
        long? PlannedBytes = null, int? SelectedFiles = null, long? SelectedBytes = null,
        long? ApprovalMs = null, long? DuplicateCheckMs = null, string? LastPhase = null,
        int? HttpStatus = null, bool? Retryable = null, int? ProcessedFiles = null);

    internal static string? Correlate(string id) => string.IsNullOrEmpty(id) ? null :
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id)))[..20];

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

    private static string? SafeCode(string? code) => code switch
    {
        null => null,
        "credential_rejected" or "unsupported_windows_version" or "file_unavailable" or "not_processed"
        or "transfer_denied" or "transfer_expired" or "transfer_manifest_mismatch" or "transfer_grant_rejected"
        or "invalid_transfer_manifest" or "file_too_large" or "invalid_file_count" or "tls_identity_error"
        or "network_unavailable" or "receiver_redirect" or "receiver_response_too_large" or "pairing_closed"
        or "receiver_identity_changed" or "file_missing" or "file_changed" or "disk_full" or "file_exists"
        or "chunk_failed" or "file_conflict" or "receiver_error" or "network_error" or "receiver_timeout"
        or "HttpRequestException" or "TimeoutException" or "IOException" or "UnauthorizedAccessException" => code,
        _ => "other_error"
    };

    internal static string Serialize(DateTimeOffset now, string direction, string outcome,
        Counts? counts, long? bytes, TransferTiming? timing, string? errorCode, long? acknowledgedBytes, Context? context = null)
    {
        if (context != null)
            context = context with { Items = context.Items.Select(item => item with { ErrorCode = SafeCode(item.ErrorCode) }).ToArray() };
        errorCode = SafeCode(errorCode);
        var items = context?.Items;
        var measured = items?.Where(i => i.Chunks.HasValue).ToArray();
        var errors = items?.Where(i => i.ErrorCode != null).GroupBy(i => i.ErrorCode!)
            .ToDictionary(group => group.Key, group => group.Count());
        bool hasMeasurements = measured is { Length: > 0 };
        long? planned = context?.PlannedBytes;
        var report = new
        {
            summary = new { direction, outcome, completedUtc = now, files = counts, completedBytes = bytes,
                selectedSize = context?.SelectedBytes is long selection ? FormatSize(selection) : null,
                acknowledgedSize = acknowledgedBytes is long confirmed ? FormatSize(confirmed) : null,
                retryCount = hasMeasurements ? measured!.Sum(i => i.Retries) : (int?)null,
                issues = errors, errorCode,
                size = bytes.HasValue ? FormatSize(bytes.Value) : null, durationAndSpeed = Format(timing) },
            diagnostics = new { schemaVersion = 3,
                errorsByCode = errors,
                perFileTimingsOverlap = true,
                acknowledgedChunks = hasMeasurements ? measured!.Sum(i => i.Chunks) : (int?)null,
                payloadPercent = planned is > 0 && acknowledgedBytes.HasValue
                    ? (double?)Math.Round(100d * acknowledgedBytes.Value / planned.Value, 3) : null,
                remainingPayloadBytes = planned.HasValue && acknowledgedBytes.HasValue
                    ? (long?)Math.Max(0, planned.Value - acknowledgedBytes.Value) : null,
                fileStatistics = items is { Length: > 0 } ? new
                {
                    smallestBytes = items.Min(i => i.Bytes), largestBytes = items.Max(i => i.Bytes),
                    byState = items.GroupBy(i => i.State).Select(group => new
                        { state = group.Key, files = group.Count(), bytes = group.Sum(i => i.Bytes) }),
                    renamedFiles = items.Any(i => i.Renamed.HasValue) ? (int?)items.Count(i => i.Renamed == true) : null,
                    skippedBeforeUploadBytes = direction == "sent" ? (long?)items.Where(i => i.DuplicateStage == "preflight").Sum(i => i.Bytes) : null
                } : null,
                context, itemCount = context?.Items.Length,
                skippedBytes = context?.Items.Where(i => i.State.Equals("skipped", StringComparison.OrdinalIgnoreCase)).Sum(i => i.Bytes),
                totalAttemptMs = context?.RequestedUtc is { } start ? (long?)Math.Max(0, (now - start).TotalMilliseconds) : null,
                build = typeof(TransferReport).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                    .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion,
                runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                os = Environment.OSVersion.VersionString, architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                completedBytesMatchAcknowledged = bytes.HasValue && acknowledgedBytes.HasValue ? (bool?)(bytes == acknowledgedBytes) : null, environment = ApplicationEnvironment.Current.Name,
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
