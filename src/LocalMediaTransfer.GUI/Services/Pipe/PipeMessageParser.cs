using System;
using System.Collections.Generic;
using System.Text.Json;

namespace LocalMediaTransfer.GUI.Services
{
    internal enum PipeMessageKind
    {
        Metrics,
        Log,
        TransferHistory,
        PairingRequest,
        NativePairingRequest,
        NativePairingComplete,
        NativeReconnected,
        NativeTransferRequest,
        NativeTransferResult,
        NativeFilePage,
        TrustedDevices,
        BrowserLinkConsumed,
        CommandResult
    }

    internal sealed record PipeMessage(PipeMessageKind Kind, object? Payload);

    internal readonly record struct PipeParseResult(
        bool Success,
        PipeMessage? Message,
        string? Diagnostic)
    {
        public static PipeParseResult Parsed(PipeMessage message) => new(true, message, null);
        public static PipeParseResult Ignored(string diagnostic) => new(false, null, diagnostic);
    }

    internal static class PipeMessageParser
    {
        public static PipeParseResult Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var type = root.GetProperty("type").GetString();
                var data = root.GetProperty("data");

                return type switch
                {
                    "metrics" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.Metrics,
                        new MetricsData
                        {
                            SpeedMBps = PipeValueValidator.NonNegativeFinite(
                                data.GetProperty("speedMBps").GetDouble(),
                                4_000_000,
                                "speedMBps"),
                            SpeedAvailable = !data.TryGetProperty("speedAvailable", out JsonElement available) || available.GetBoolean(),
                            SpeedFreshForMs = data.TryGetProperty("speedFreshForMs", out JsonElement freshness)
                                ? PipeValueValidator.NonNegativeInt(freshness.GetInt32(), 30000, "speedFreshForMs")
                                : 2000,
                            RateComponents = data.TryGetProperty("rateComponents", out JsonElement components)
                                ? ParseRateComponents(components) : null,
                            FilesTransferred = PipeValueValidator.NonNegativeInt(
                                data.GetProperty("filesTransferred").GetInt32(),
                                10_000_000,
                                "filesTransferred"),
                            TotalBytes = PipeValueValidator.NonNegativeLong(
                                data.GetProperty("totalBytes").GetInt64(),
                                long.MaxValue,
                                "totalBytes"),
                            DurationSeconds = PipeValueValidator.NonNegativeLong(
                                data.GetProperty("durationSeconds").GetInt64(),
                                315_576_000,
                                "durationSeconds"),
                            IsActive = data.GetProperty("isActive").GetBoolean()
                        })),
                    "log" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.Log,
                        new LogData
                        {
                            Level = PipeValueValidator.DisplayText(
                                data.GetProperty("level").GetString() ?? "INFO",
                                16),
                            Message = PipeValueValidator.DisplayText(
                                data.GetProperty("message").GetString() ?? "",
                                PipeValueValidator.MaxLogMessageLength),
                            Timestamp = data.GetProperty("timestamp").GetInt64()
                        })),
                    "transfer_history" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.TransferHistory,
                        ParseTransferHistory(data))),
                    "pairing_request" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.PairingRequest,
                        new PairingRequestData
                        {
                            RequestId = PipeValueValidator.Identifier(data.GetProperty("requestId").GetString() ?? "", 64, "requestId"),
                            DeviceId = PipeValueValidator.Identifier(
                                data.GetProperty("deviceId").GetString() ?? "",
                                128,
                                "deviceId"),
                            DeviceName = PipeValueValidator.DisplayText(
                                data.GetProperty("deviceName").GetString() ?? "Phone",
                                100),
                            IpAddress = PipeValueValidator.DisplayText(
                                data.GetProperty("ip").GetString() ?? "",
                                64)
                        })),
                    "native_pairing_request" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.NativePairingRequest,
                        new NativePairingRequestData
                        {
                            RequestId = PipeValueValidator.Identifier(
                                data.GetProperty("requestId").GetString() ?? "", 64, "requestId"),
                            DeviceId = PipeValueValidator.Identifier(
                                data.GetProperty("deviceId").GetString() ?? "", 128, "deviceId"),
                            DeviceName = PipeValueValidator.DisplayText(
                                data.GetProperty("deviceName").GetString() ?? "Windows computer", 100),
                            IpAddress = PipeValueValidator.DisplayText(
                                data.GetProperty("ip").GetString() ?? "", 64),
                            SecurityCode = PipeValueValidator.DisplayText(
                                data.GetProperty("securityCode").GetString() ?? "", 16)
                        })),
                    "native_reconnected" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.NativeReconnected, PipeValueValidator.DisplayText(
                            data.GetProperty("deviceName").GetString() ?? "Windows computer", 100))),
                    "native_pairing_complete" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.NativePairingComplete, PipeValueValidator.DisplayText(
                            data.GetProperty("deviceName").GetString() ?? "Windows computer", 100))),
                    "native_transfer_request" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.NativeTransferRequest,
                        ParseNativeTransferRequest(data))),
                    "native_file_page" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.NativeFilePage, new NativeFilePage(
                            PipeValueValidator.Identifier(data.GetProperty("requestId").GetString() ?? "", 64, "requestId"),
                            PipeValueValidator.NonNegativeInt(data.GetProperty("offset").GetInt32(), 9999, "offset"),
                            ReadFiles(data, true)))),
                    "native_transfer_result" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.NativeTransferResult, ParseNativeTransferResult(data))),
                    "trusted_devices" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.TrustedDevices,
                        ParseTrustedDevices(data))),
                    "browser_link_consumed" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.BrowserLinkConsumed,
                        null)),
                    "command_result" => PipeParseResult.Parsed(new PipeMessage(
                        PipeMessageKind.CommandResult,
                        new CommandResultData
                        {
                            RequestId = PipeValueValidator.Identifier(
                                data.GetProperty("requestId").GetString() ?? "",
                                64,
                                "requestId"),
                            Success = data.GetProperty("success").GetBoolean(),
                            Error = data.TryGetProperty("error", out JsonElement error)
                                ? PipeValueValidator.DisplayText(
                                    error.GetString() ?? "",
                                    256)
                                : ""
                        })),
                    _ => PipeParseResult.Ignored($"PipeClient ignored unknown message type '{type ?? "<missing>"}'")
                };
            }
            catch (JsonException)
            {
                return PipeParseResult.Ignored("PipeClient received malformed JSON message");
            }
            catch (Exception ex)
            {
                return PipeParseResult.Ignored($"PipeClient failed to process message: {ex.Message}");
            }
        }

        private static IReadOnlyList<SpeedComponentData> ParseRateComponents(JsonElement data)
        {
            var result = new List<SpeedComponentData>();
            foreach (JsonElement component in data.EnumerateArray())
            {
                if (result.Count >= 32) throw new JsonException("Too many live speed components.");
                result.Add(new SpeedComponentData(
                    PipeValueValidator.NonNegativeFinite(
                        component.GetProperty("speedMBps").GetDouble(), 1_000_000, "speedMBps"),
                    PipeValueValidator.NonNegativeInt(
                        component.GetProperty("freshForMs").GetInt32(), 30000, "freshForMs")));
            }
            return result;
        }

        private static IReadOnlyList<TransferHistoryData> ParseTransferHistory(JsonElement data)
        {
            static long? OptionalNumber(JsonElement item, string key, long max = long.MaxValue) =>
                item.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number &&
                field.TryGetInt64(out long value) && value >= 0 && value <= max ? value : null;

            var history = new List<TransferHistoryData>();
            foreach (var item in data.EnumerateArray())
            {
                if (history.Count >= PipeValueValidator.MaxTransferHistoryEntries)
                {
                    throw new JsonException("Transfer history exceeds the GUI limit.");
                }
                history.Add(new TransferHistoryData
                {
                    SessionId = PipeValueValidator.Identifier(
                        item.GetProperty("sessionId").GetString() ?? "",
                        128,
                        "sessionId"),
                    CompletedAt = PipeValueValidator.UnixMilliseconds(
                        item.GetProperty("completedAt").GetInt64(),
                        "completedAt"),
                    SelectedFiles = PipeValueValidator.NonNegativeInt(item.GetProperty("selectedFiles").GetInt32(), 1_000_000, "selectedFiles"),
                    UploadedFiles = PipeValueValidator.NonNegativeInt(item.GetProperty("uploadedFiles").GetInt32(), 1_000_000, "uploadedFiles"),
                    SkippedFiles = PipeValueValidator.NonNegativeInt(item.GetProperty("skippedFiles").GetInt32(), 1_000_000, "skippedFiles"),
                    FailedFiles = PipeValueValidator.NonNegativeInt(item.GetProperty("failedFiles").GetInt32(), 1_000_000, "failedFiles"),
                    SelectedBytes = PipeValueValidator.NonNegativeLong(item.GetProperty("selectedBytes").GetInt64(), long.MaxValue, "selectedBytes"),
                    SelectedMediaBytes = PipeValueValidator.NonNegativeLong(
                        item.TryGetProperty("selectedMediaBytes", out JsonElement selectedMediaBytes)
                            ? selectedMediaBytes.GetInt64()
                            : item.GetProperty("selectedBytes").GetInt64(),
                        long.MaxValue,
                        "selectedMediaBytes"),
                    AdditionalComponentsBytes = PipeValueValidator.NonNegativeLong(
                        item.TryGetProperty("additionalComponentsBytes", out JsonElement additionalBytes)
                            ? additionalBytes.GetInt64()
                            : 0,
                        long.MaxValue,
                        "additionalComponentsBytes"),
                    SelectedMediaFiles = PipeValueValidator.NonNegativeInt(
                        item.TryGetProperty("selectedMediaFiles", out JsonElement selectedMediaFiles)
                            ? selectedMediaFiles.GetInt32()
                            : item.GetProperty("selectedFiles").GetInt32(),
                        1_000_000,
                        "selectedMediaFiles"),
                    AdditionalComponentsFiles = PipeValueValidator.NonNegativeInt(
                        item.TryGetProperty("additionalComponentsFiles", out JsonElement additionalFiles)
                            ? additionalFiles.GetInt32()
                            : 0,
                        1_000_000,
                        "additionalComponentsFiles"),
                    UploadedBytes = PipeValueValidator.NonNegativeLong(item.GetProperty("uploadedBytes").GetInt64(), long.MaxValue, "uploadedBytes"),
                    SkippedBytes = PipeValueValidator.NonNegativeLong(item.GetProperty("skippedBytes").GetInt64(), long.MaxValue, "skippedBytes"),
                    CheckDurationMs = OptionalNumber(item, "checkDurationMs", 315_576_000_000),
                    UploadDurationMs = OptionalNumber(item, "uploadDurationMs", 315_576_000_000),
                    AvoidedBytes = OptionalNumber(item, "avoidedBytes"),
                    FinalizationDuplicateBytes = OptionalNumber(item, "finalizationDuplicateBytes"),
                    Retries = (int?)OptionalNumber(item, "retries", int.MaxValue),
                    SelectedAssets = (int?)OptionalNumber(item, "selectedAssets", int.MaxValue),
                    ExpandedFiles = (int?)OptionalNumber(item, "expandedFiles", int.MaxValue),
                    CompletionStatus = item.TryGetProperty("completionStatus", out var status) &&
                        status.ValueKind == JsonValueKind.String &&
                        status.GetString() is "completed" or "mixed" or "cancelled" or "fatal" ? status.GetString() : null,
                    TotalDurationMs = PipeValueValidator.NonNegativeLong(item.GetProperty("totalDurationMs").GetInt64(), 315_576_000_000, "totalDurationMs"),
                    AverageSpeedMBps = PipeValueValidator.NonNegativeFinite(item.GetProperty("averageSpeedMBps").GetDouble(), 1_000_000, "averageSpeedMBps"),
                    PeakSpeedMBps = PipeValueValidator.NonNegativeFinite(item.GetProperty("peakSpeedMBps").GetDouble(), 1_000_000, "peakSpeedMBps")
                });
            }

            return history;
        }

        private static NativeTransferRequestData ParseNativeTransferRequest(JsonElement data)
        {
            var names = new List<string>();
            int count = PipeValueValidator.NonNegativeInt(
                data.GetProperty("fileCount").GetInt32(), 10_000, "fileCount");
            bool fullList = data.TryGetProperty("fileNames", out var filenames);
            if (!fullList) filenames = data.GetProperty("sampleNames");
            foreach (JsonElement name in filenames.EnumerateArray())
            {
                if (names.Count >= count || names.Count >= (fullList ? 1000 : 5))
                    throw new JsonException("Too many transfer file names.");
                names.Add(PipeValueValidator.DisplayText(name.GetString() ?? "", 200));
            }
            if (fullList && names.Count != count) throw new JsonException("Incomplete transfer file list.");
            return new NativeTransferRequestData
            {
                RequestId = PipeValueValidator.Identifier(
                    data.GetProperty("requestId").GetString() ?? "", 64, "requestId"),
                DeviceId = PipeValueValidator.Identifier(
                    data.GetProperty("deviceId").GetString() ?? "", 128, "deviceId"),
                DeviceName = PipeValueValidator.DisplayText(
                    data.GetProperty("deviceName").GetString() ?? "Windows computer", 100),
                IpAddress = PipeValueValidator.DisplayText(
                    data.GetProperty("ip").GetString() ?? "", 64),
                FileCount = count,
                TotalBytes = PipeValueValidator.NonNegativeLong(
                    data.GetProperty("totalBytes").GetInt64(), long.MaxValue, "totalBytes"),
                FileNames = names
            };
        }

        private static NativeTransferResultData ParseNativeTransferResult(JsonElement data)
        {
            string outcome = data.GetProperty("outcome").GetString() ?? "";
            if (outcome is not ("transfer_completed" or "transfer_cancelled" or "transfer_failed"))
                throw new JsonException("Invalid transfer outcome.");
            var files = ReadFiles(data, false);
            return ReadResult(data, outcome, files);
        }

        private static List<ReceivedTransferFile> ReadFiles(JsonElement data, bool page)
        {
            var files = new List<ReceivedTransferFile>();
            foreach (JsonElement file in data.GetProperty("files").EnumerateArray())
            {
                if (files.Count >= (page ? 256 : 1000) || file.GetArrayLength() != 3)
                    throw new JsonException("Invalid transfer result file list.");
                string state = file[1].GetString() ?? "";
                if (!(page && state == "pending") && state is not ("received" or "skipped" or "not_received"))
                    throw new JsonException("Invalid transfer file result.");
                files.Add(new ReceivedTransferFile(
                    PipeValueValidator.DisplayText(file[0].GetString() ?? "", 255), state,
                    PipeValueValidator.NonNegativeLong(file[2].GetInt64(), long.MaxValue, "sizeBytes")));
            }
            return files;
        }

        private static NativeTransferResultData ReadResult(JsonElement data, string outcome, List<ReceivedTransferFile> files)
        {
            NativeTransferResultTotals? totals = null;
            if (data.TryGetProperty("totals", out var aggregate))
            {
                totals = new NativeTransferResultTotals(
                    PipeValueValidator.NonNegativeInt(aggregate.GetProperty("received").GetInt32(), 10_000, "received"),
                    PipeValueValidator.NonNegativeInt(aggregate.GetProperty("skipped").GetInt32(), 10_000, "skipped"),
                    PipeValueValidator.NonNegativeInt(aggregate.GetProperty("notReceived").GetInt32(), 10_000, "notReceived"),
                    PipeValueValidator.NonNegativeLong(aggregate.GetProperty("savedBytes").GetInt64(), long.MaxValue, "savedBytes"));
                if (totals.Received + totals.Skipped + totals.NotReceived > 10_000)
                    throw new JsonException("Invalid transfer result totals.");
            }
            return new NativeTransferResultData(
                PipeValueValidator.Identifier(data.GetProperty("requestId").GetString() ?? "", 64, "requestId"),
                PipeValueValidator.DisplayText(data.GetProperty("deviceName").GetString() ?? "", 100),
                outcome, files, totals, data.TryGetProperty("timing", out var value) &&
                    value.ValueKind == JsonValueKind.String ? TransferTiming.Parse(value.GetString()) : null);
        }

        private static IReadOnlyList<TrustedDeviceData> ParseTrustedDevices(JsonElement data)
        {
            var devices = new List<TrustedDeviceData>();
            foreach (var item in data.EnumerateArray())
            {
                if (devices.Count >= PipeValueValidator.MaxTrustedDevices)
                {
                    throw new JsonException("Trusted-device data exceeds the GUI limit.");
                }
                devices.Add(new TrustedDeviceData
                {
                    DeviceId = PipeValueValidator.Identifier(item.GetProperty("id").GetString() ?? "", 128, "id"),
                    DeviceName = PipeValueValidator.DisplayText(item.GetProperty("name").GetString() ?? "Phone", 100),
                    LastIp = PipeValueValidator.DisplayText(item.GetProperty("lastIp").GetString() ?? "", 64),
                    LastSeenUnix = PipeValueValidator.OptionalUnixSeconds(item.GetProperty("lastSeenUnix").GetInt64(), "lastSeenUnix")
                    ,ClientType = item.TryGetProperty("clientType", out JsonElement clientType)
                        ? PipeValueValidator.Identifier(clientType.GetString() ?? "ios", 32, "clientType") : "ios"
                    ,AuthorizationMode = item.TryGetProperty("authorizationMode", out JsonElement mode)
                        ? PipeValueValidator.Identifier(mode.GetString() ?? "direct_upload", 32, "authorizationMode") : "direct_upload"
                });
            }

            return devices;
        }
    }
}
