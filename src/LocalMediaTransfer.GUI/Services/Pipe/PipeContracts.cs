using System;
using System.Collections.Generic;

namespace LocalMediaTransfer.GUI.Services
{
    public readonly record struct PipeCommandAcknowledgement(
        bool Success,
        string Error)
    {
        public static PipeCommandAcknowledgement Ok() => new(true, "");
        public static PipeCommandAcknowledgement Failed(string error) =>
            new(false, string.IsNullOrWhiteSpace(error) ? "Command failed." : error);
    }

    internal sealed class CommandResultData
    {
        public string RequestId { get; set; } = "";
        public bool Success { get; set; }
        public string Error { get; set; } = "";
    }

    public sealed class PairingRequestData
    {
        public string RequestId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string IpAddress { get; set; } = "";
    }

    public sealed class NativePairingRequestData
    {
        public string RequestId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string IpAddress { get; set; } = "";
        public string SecurityCode { get; set; } = "";
    }

    public sealed class NativeTransferRequestData
    {
        public string RequestId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string IpAddress { get; set; } = "";
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
        public IReadOnlyList<string> FileNames { get; set; } = Array.Empty<string>();
    }

    internal sealed record NativeFilePage(string Id, int Offset, List<ReceivedTransferFile> Files);

    // One ordered stream per pipe. Never mix requests or present partial pages as complete.
    internal sealed class NativeFilePages
    {
        private string? _id;
        private List<ReceivedTransferFile> _files = new();

        internal void Add(NativeFilePage page)
        {
            if (page.Offset == 0) { _id = page.Id; _files = new(); }
            if (_id != page.Id || page.Offset != _files.Count || page.Files.Count == 0 ||
                page.Offset + page.Files.Count > 10000)
            {
                _id = null;
                _files.Clear();
                return;
            }
            _files.AddRange(page.Files);
        }

        internal List<ReceivedTransferFile>? Take(string id, int count, bool pending)
        {
            var files = _files;
            bool complete = id == _id && count == files.Count &&
                files.TrueForAll(file => (file.State == "pending") == pending);
            _id = null;
            _files = new();
            return complete ? files : null;
        }
    }

    public sealed record ReceivedTransferFile(string Name, string State, long SizeBytes);

    public sealed record NativeTransferResultTotals(int Received, int Skipped, int NotReceived, long SavedBytes);

    public sealed record NativeTransferResultData(
        string RequestId, string DeviceName, string Outcome, IReadOnlyList<ReceivedTransferFile> Files,
        NativeTransferResultTotals? Totals = null, TransferTiming? Timing = null);

    public sealed record TransferTiming(long ElapsedMs, double AverageMBps, double PeakMBps)
    {
        internal static TransferTiming? Parse(string? raw)
        {
            if (raw is not { Length: <= 64 }) return null;
            string[] values = raw.Split(',');
            if (values.Length != 3 || !long.TryParse(values[0], out long ms) ||
                !long.TryParse(values[1], out long average) || !long.TryParse(values[2], out long peak) ||
                ms < 0 || ms > 604800000 || average < 0 || peak < 0) return null;
            return new(ms, average / 1e6, peak / 1e6);
        }
    }

    public sealed class TrustedDeviceData
    {
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string LastIp { get; set; } = "";
        public long LastSeenUnix { get; set; }
        public string ClientType { get; set; } = "ios";
        public string AuthorizationMode { get; set; } = "direct_upload";
        public string DeviceIcon => "ms-appx:///Assets/Devices/" + (ClientType switch
        {
            "windows" when DeviceName.Contains("laptop", StringComparison.OrdinalIgnoreCase) ||
                DeviceName.Contains("notebook", StringComparison.OrdinalIgnoreCase) => "laptop",
            "windows" => "desktop",
            "android" => "android",
            _ => "iphone"
        }) + ".svg";
        public string DeviceTypeText => ClientType == "windows"
            ? "Windows computer · approval required for every transfer"
            : ClientType == "android"
                ? "Android phone · direct upload credential"
                : "iPhone · direct upload credential";
        public string LastSeenText => LastSeenUnix > 0
            ? $"Last connected {DateTimeOffset.FromUnixTimeSeconds(LastSeenUnix).ToLocalTime():g}"
            : "Not connected yet";
    }

    public sealed record SpeedComponentData(double SpeedMBps, int FreshForMs);
    public sealed record MetricsSnapshot(MetricsData Metrics, DateTimeOffset ReceivedAt);

    /// <summary>Real-time metrics from the C++ server.</summary>
    public sealed class MetricsData
    {
        public double SpeedMBps { get; set; }
        public bool SpeedAvailable { get; set; }
        public int SpeedFreshForMs { get; set; }
        public IReadOnlyList<SpeedComponentData>? RateComponents { get; set; }
        public int FilesTransferred { get; set; }
        public long TotalBytes { get; set; }
        public long DurationSeconds { get; set; }
        public bool IsActive { get; set; }

        public double? FreshSpeedAt(DateTimeOffset receivedAt, DateTimeOffset now)
        {
            if (!SpeedAvailable || !IsActive || now < receivedAt) return null;
            TimeSpan age = now - receivedAt;
            if (RateComponents is { } components)
            {
                double total = 0;
                bool hasFreshComponent = false;
                foreach (SpeedComponentData component in components)
                {
                    if (component.FreshForMs <= 0 ||
                        age >= TimeSpan.FromMilliseconds(component.FreshForMs)) continue;
                    total += component.SpeedMBps;
                    hasFreshComponent = true;
                }
                return hasFreshComponent ? total : null;
            }
            return SpeedFreshForMs > 0 && age < TimeSpan.FromMilliseconds(SpeedFreshForMs)
                ? SpeedMBps : null;
        }
    }

    /// <summary>Log entry from the C++ server.</summary>
    public sealed class LogData
    {
        public string Level { get; set; } = "";
        public string Message { get; set; } = "";
        public long Timestamp { get; set; }
    }

    public sealed class TransferHistoryData
    {
        public string SessionId { get; set; } = "";
        public long CompletedAt { get; set; }
        public int SelectedFiles { get; set; }
        public int UploadedFiles { get; set; }
        public int SkippedFiles { get; set; }
        public int FailedFiles { get; set; }
        public long SelectedBytes { get; set; }
        public long SelectedMediaBytes { get; set; }
        public long AdditionalComponentsBytes { get; set; }
        public int SelectedMediaFiles { get; set; }
        public int AdditionalComponentsFiles { get; set; }
        public long UploadedBytes { get; set; }
        public long SkippedBytes { get; set; }
        public long? CheckDurationMs { get; init; }
        public long? UploadDurationMs { get; init; }
        public long? AvoidedBytes { get; init; }
        public long? FinalizationDuplicateBytes { get; init; }
        public int? Retries { get; init; }
        public int? SelectedAssets { get; init; }
        public int? ExpandedFiles { get; init; }
        public string? CompletionStatus { get; init; }
        public long TotalDurationMs { get; set; }
        public double AverageSpeedMBps { get; set; }
        public double PeakSpeedMBps { get; set; }
    }
}
