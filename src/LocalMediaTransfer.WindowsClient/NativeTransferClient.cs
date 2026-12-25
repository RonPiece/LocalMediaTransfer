using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace LocalMediaTransfer.WindowsClient;

public sealed class NativeTransferClient
{
    private const int DefaultParallelFiles = 6;
    public const int MaxSelectionFiles = 10_000;

    public static long MaximumFileBytes(int chunkSizeBytes)
    {
        if (chunkSizeBytes <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSizeBytes));
        return Math.Min(TransferLimits.MaxFileBytes, (long)TransferLimits.MaxChunksPerFile * chunkSizeBytes);
    }

    public static IReadOnlyList<TransferSource> PrepareFiles(IEnumerable<string> paths,
        string clientSessionId)
    {
        if (clientSessionId.Length != 36 || !clientSessionId.StartsWith("win-",
            StringComparison.Ordinal))
            throw new ArgumentException("Invalid native transfer session ID.");
        string[] selected = paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(TransferLimits.MaxQueuedFiles + 1).ToArray();
        if (selected.Length is 0 or > TransferLimits.MaxQueuedFiles)
            throw new NativeClientException("invalid_file_count",
                "Select between 1 and 1,000 files.");
        var files = new List<TransferSource>(selected.Length);
        foreach (string path in selected)
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                throw new NativeClientException("file_missing", $"{info.Name} no longer exists.");
            if (info.Length <= 0)
                throw new NativeClientException("zero_byte_file",
                    $"{info.Name} is empty and cannot be transferred.");
            files.Add(new TransferSource(clientSessionId + "-" +
                NativeSecurity.GenerateHex(8), info.FullName, info.Name, info.Length));
        }
        return files;
    }

    internal static TransferSource[] BindSelection(IReadOnlyList<TransferSource> sources)
    {
        string sessionId = "win-" + NativeSecurity.GenerateHex(16);
        return sources.Select((file, index) => file with { FileId = $"{sessionId}-{index}" }).ToArray();
    }

    public async Task<NativeTransferSummary> SendSelectionAsync(TrustedReceiver receiver,
        IReadOnlyList<TransferSource> sources, bool skipExactDuplicates,
        IProgress<NativeTransferProgress>? progress, CancellationToken cancellationToken)
    {
        // Picker and drop batches have independent local IDs. Bind every send to one fresh grant.
        var prepared = BindSelection(sources);
        var originalIds = prepared.Zip(sources).ToDictionary(pair => pair.First.FileId, pair => pair.Second.FileId);
        TransferFileResult RestoreId(TransferFileResult file) => file with { FileId = originalIds[file.FileId] };
        var summary = await SendAsync(receiver, prepared, skipExactDuplicates,
            new MappedProgress(progress, RestoreId), cancellationToken);
        return summary with { Files = summary.Files.Select(RestoreId).ToArray() };
    }

    private sealed class MappedProgress(IProgress<NativeTransferProgress>? inner,
        Func<TransferFileResult, TransferFileResult> restore) : IProgress<NativeTransferProgress>
    {
        public void Report(NativeTransferProgress value) =>
            inner?.Report(value.File is { } file ? value with { File = restore(file) } : value);
    }

    public async Task<NativeTransferSummary> SendAsync(TrustedReceiver receiver,
        IReadOnlyList<TransferSource> sources, bool skipExactDuplicates,
        IProgress<NativeTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        ValidateSources(sources);
        string clientSessionId = sources[0].FileId[..36];
        using HttpClient client = NativeSecurity.CreatePinnedClient(
            receiver.HttpsBaseUri, receiver.CertificateFingerprint);
        ClientConfiguration configuration = await NativeTransferAuthorization
            .GetConfigurationAsync(client,
            cancellationToken);
        if (sources.Any(file => file.SizeBytes > MaximumFileBytes(configuration.ChunkSizeBytes)))
            throw new NativeClientException("file_too_large",
                "A selected file exceeds the receiver's 10,000-chunk limit. Split it before sending.", false);
        var approvalTimer = Stopwatch.StartNew();
        TransferApproval approval = await NativeTransferAuthorization.RequestApprovalAsync(
            client, receiver,
            clientSessionId, sources, skipExactDuplicates, cancellationToken);
        approvalTimer.Stop();
        long? checkMs = null;
        var telemetry = new NativeTransferTelemetry(client, approval, clientSessionId);
        await telemetry.StartAsync();
        var results = new ConcurrentDictionary<string, TransferFileResult>();
        long planned = sources.Sum(file => file.SizeBytes);
        int terminal = 0;
        bool checking = skipExactDuplicates;
        Stopwatch timer = Stopwatch.StartNew();
        var rate = new NativeTransferRateTracker(Stopwatch.GetTimestamp());
        string outcome = "transfer_failed";

        double AverageMediaMBps() => timer.Elapsed.TotalSeconds <= 0 ? 0 :
            rate.AcknowledgedBytes / timer.Elapsed.TotalSeconds / 1_000_000d;

        void Report(TransferFileResult? file = null, long newlyAcknowledged = 0)
        {
            long bytes;
            double current;
            lock (rate)
            {
                long ticks = Stopwatch.GetTimestamp();
                if (newlyAcknowledged > 0) rate.Acknowledge(newlyAcknowledged, ticks);
                bytes = rate.AcknowledgedBytes;
                current = rate.CurrentMBps(ticks);
            }
            telemetry.RecordCurrentMediaRate(current);
            progress?.Report(new NativeTransferProgress(bytes, planned,
                Volatile.Read(ref terminal), sources.Count, current, file, timer.ElapsedMilliseconds, checking));
        }

        try
        {
            Report();
            await using var displayTimer = new Timer(_ => Report(), null, 1000, 1000);
            var skipped = new HashSet<string>();
            if (skipExactDuplicates)
            {
                foreach (var page in sources.Chunk(128))
                {
                    skipped.UnionWith(await NativeDuplicatePreflight.RunAsync(client, approval, page, results,
                        () => { Interlocked.Increment(ref terminal); Report(); }, cancellationToken));
                }
            }
            checkMs = skipExactDuplicates ? timer.ElapsedMilliseconds : 0;
            TransferSource[] pending = sources
                .Where(file => !skipped.Contains(file.FileId)).ToArray();
            lock (rate)
            {
                planned = pending.Sum(file => file.SizeBytes);
                checking = false;
            }
            Report();
            await BoundedWorkerPool.RunAsync(pending,
                Math.Clamp(configuration.ParallelFiles, 1, DefaultParallelFiles),
                async (_, file, workerToken) =>
                {
                    var measurements = new UploadMeasurements(bytes => Report(newlyAcknowledged: bytes));
                    try
                    {
                        TransferFileResult result = await NativeUploadWorker.UploadFileAsync(
                            client, approval,
                            file, configuration.ChunkSizeBytes, skipExactDuplicates,
                            measurements, workerToken);
                        result = result with { Stats = measurements.Snapshot() };
                        results[file.FileId] = result;
                        Interlocked.Increment(ref terminal);
                        Report(result);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        results[file.FileId] = new(file.FileId, file.Name,
                            TransferFileState.Cancelled, Stats: measurements.Snapshot());
                        Interlocked.Increment(ref terminal);
                        throw;
                    }
                    catch (NativeClientException exception)
                    {
                        if (IsSessionFatal(exception)) throw;
                        var failed = new TransferFileResult(file.FileId, file.Name,
                            TransferFileState.Failed, ErrorCode: exception.Code, Stats: measurements.Snapshot());
                        results[file.FileId] = failed;
                        Interlocked.Increment(ref terminal);
                        Report(failed);
                    }
                    catch (Exception exception) when (exception is IOException or
                        UnauthorizedAccessException)
                    {
                        var failed = new TransferFileResult(file.FileId, file.Name,
                            TransferFileState.Failed, ErrorCode: "file_unavailable", Stats: measurements.Snapshot());
                        results[file.FileId] = failed;
                        Interlocked.Increment(ref terminal);
                        Report(failed);
                    }
                },
                exception => exception is NativeClientException native && IsSessionFatal(native),
                cancellationToken);
            timer.Stop();
            outcome = "transfer_completed";
            return new NativeTransferSummary(sources.Select(file =>
                results.TryGetValue(file.FileId, out TransferFileResult? result) ? result :
                new TransferFileResult(file.FileId, file.Name, TransferFileState.Failed,
                    ErrorCode: "not_processed")).ToArray(),
                rate.AcknowledgedBytes, AverageMediaMBps(), rate.PeakMBps, false, timer.ElapsedMilliseconds,
                approval.RequestId, configuration.ChunkSizeBytes, Math.Clamp(configuration.ParallelFiles, 1, DefaultParallelFiles),
                approvalTimer.ElapsedMilliseconds, checkMs ?? timer.ElapsedMilliseconds, checkMs.HasValue ? planned : null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            timer.Stop();
            outcome = "transfer_cancelled";
            return new NativeTransferSummary(sources.Select(file =>
                results.TryGetValue(file.FileId, out TransferFileResult? result) ? result :
                new TransferFileResult(file.FileId, file.Name, TransferFileState.Cancelled))
                .ToArray(), rate.AcknowledgedBytes, AverageMediaMBps(), rate.PeakMBps, true, timer.ElapsedMilliseconds,
                approval.RequestId, configuration.ChunkSizeBytes, Math.Clamp(configuration.ParallelFiles, 1, DefaultParallelFiles),
                approvalTimer.ElapsedMilliseconds, checkMs ?? timer.ElapsedMilliseconds, checkMs.HasValue ? planned : null);
        }
        finally
        {
            try
            {
                timer.Stop();
                await telemetry.FinishAsync(outcome);
            }
            finally
            {
                await NativeTransferAuthorization.BestEffortCancelAsync(client, approval, outcome,
                    CancellationToken.None, timer.ElapsedMilliseconds, AverageMediaMBps(), rate.PeakMBps);
            }
        }
    }

    private static void ValidateSources(IReadOnlyList<TransferSource> sources)
    {
        if (sources.Count is 0 or > MaxSelectionFiles) throw new NativeClientException(
            "invalid_file_count", "Select between 1 and 10,000 files.");
        if (sources.Any(file => file.SizeBytes <= 0 || file.Name.Length == 0 ||
            file.SizeBytes > TransferLimits.MaxFileBytes))
            throw new NativeClientException("invalid_transfer_manifest",
                "One or more selected files cannot be transferred.");
        string prefix = sources[0].FileId[..Math.Min(36, sources[0].FileId.Length)];
        if (prefix.Length != 36 || sources.Any(file =>
            !file.FileId.StartsWith(prefix + "-", StringComparison.Ordinal)))
            throw new NativeClientException("invalid_transfer_manifest",
                "File IDs are not bound to one transfer session.");
    }

    internal static bool IsRetryableStatus(HttpStatusCode status) =>
        NativeUploadWorker.IsRetryableStatus(status);

    internal static bool IsSessionFatal(NativeClientException exception) =>
        exception.Code is "tls_identity_error" or "credential_rejected" or
            "transfer_grant_rejected" or "transfer_manifest_mismatch" or
            "Unauthorized" or "Invalid token" ||
        exception.StatusCode is HttpStatusCode.Unauthorized or
            HttpStatusCode.Forbidden or HttpStatusCode.InternalServerError or
            HttpStatusCode.InsufficientStorage;
}
