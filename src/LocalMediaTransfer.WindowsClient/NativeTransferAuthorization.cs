using System.Net.Http.Json;
using System.Text.Json;

namespace LocalMediaTransfer.WindowsClient;

internal sealed record ClientConfiguration(int ChunkSizeBytes, int ParallelFiles);
internal sealed record TransferApproval(string TransferId, string Token, string RequestId = "");

internal static class NativeTransferAuthorization
{
    private const int DefaultChunkBytes = TransferLimits.NativeChunkBytes;
    private const int DefaultParallelFiles = 6;

    internal static async Task<ClientConfiguration> GetConfigurationAsync(
        HttpClient client, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/config");
        using HttpResponseMessage response = await PairingClient.SendControlAsync(client,
            request, cancellationToken);
        using JsonDocument json = await PairingClient.ReadJsonAsync(response, cancellationToken);
        try
        {
            JsonElement desktop = json.RootElement.GetProperty("desktop");
            return new ClientConfiguration(
                Math.Clamp(desktop.GetProperty("chunkSizeBytes").GetInt32(),
                    64 * 1024, DefaultChunkBytes),
                Math.Clamp(desktop.GetProperty("parallelFiles").GetInt32(),
                    1, DefaultParallelFiles));
        }
        catch (Exception exception) when (exception is KeyNotFoundException or
            InvalidOperationException or FormatException or OverflowException)
        {
            throw new NativeClientException("invalid_server_response",
                "The receiver returned an invalid desktop configuration.",
                false, exception);
        }
    }

    internal static async Task<TransferApproval> RequestApprovalAsync(HttpClient client,
        TrustedReceiver receiver, string sessionId, IReadOnlyList<TransferSource> sources,
        bool skip, CancellationToken cancellationToken)
    {
        if (sources.Count > TransferLimits.MaxQueuedFiles)
        {
            using var identityRequest = new HttpRequestMessage(HttpMethod.Get, "/native/v1/identity");
            using var identityResponse = await PairingClient.SendControlAsync(client, identityRequest, cancellationToken);
            using var identity = await PairingClient.ReadJsonAsync(identityResponse, cancellationToken);
            if (!identity.RootElement.TryGetProperty("manifestVersion", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int supported) || supported != 2)
                throw new NativeClientException("unsupported_windows_version",
                    "This receiver uses an incompatible Windows transfer protocol for more than 1,000 files. Check for updates on both PCs.");

            async Task<JsonDocument> StageAsync(object body)
            {
                using var stage = new HttpRequestMessage(HttpMethod.Post, "/native/v2/transfers/stage")
                    { Content = JsonContent.Create(body) };
                stage.Headers.Add("X-Device-Credential", receiver.Credential);
                using var reply = await PairingClient.SendControlAsync(client, stage, cancellationToken);
                return await PairingClient.ReadJsonAsync(reply, cancellationToken);
            }

            using var created = await StageAsync(new
                { operation = "create", clientSessionId = sessionId, fileCount = sources.Count, skipExactDuplicates = skip });
            int offset = 0;
            foreach (var page in sources.Chunk(128))
            {
                using var appended = await StageAsync(new
                {
                    operation = "append", clientSessionId = sessionId, offset,
                    files = page.Select(file => new { fileId = file.FileId, name = file.Name, sizeBytes = file.SizeBytes })
                });
                offset += page.Length;
            }
            using var sealedManifest = await StageAsync(new { operation = "seal", clientSessionId = sessionId });
            return await WaitForApprovalAsync(client, receiver, sealedManifest.RootElement, cancellationToken);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post,
            "/native/v1/transfers/requests")
        {
            Content = JsonContent.Create(new
            {
                protocolVersion = 1,
                clientSessionId = sessionId,
                skipExactDuplicates = skip,
                files = sources.Select(file => new
                {
                    fileId = file.FileId,
                    name = file.Name,
                    sizeBytes = file.SizeBytes
                })
            })
        };
        request.Headers.Add("X-Device-Credential", receiver.Credential);
        using HttpResponseMessage response = await PairingClient.SendControlAsync(client,
            request, cancellationToken);
        using JsonDocument json = await PairingClient.ReadJsonAsync(response, cancellationToken);
        return await WaitForApprovalAsync(client, receiver, json.RootElement, cancellationToken);
    }

    private static async Task<TransferApproval> WaitForApprovalAsync(HttpClient client,
        TrustedReceiver receiver, JsonElement manifest, CancellationToken cancellationToken)
    {
        string requestId = PairingClient.RequiredString(manifest, "requestId");
        string transferId = PairingClient.RequiredString(manifest, "transferId");
        if (requestId.Length != 32 || transferId.Length != 32)
            throw new NativeClientException("invalid_server_response",
                "The receiver returned invalid transfer approval identifiers.");

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(750, cancellationToken);
            using var statusRequest = new HttpRequestMessage(HttpMethod.Post,
                $"/native/v1/transfers/requests/{requestId}/status");
            statusRequest.Headers.Add("X-Device-Credential", receiver.Credential);
            using HttpResponseMessage statusResponse = await PairingClient.SendControlAsync(
                client, statusRequest, cancellationToken);
            using JsonDocument status = await PairingClient.ReadJsonAsync(statusResponse,
                cancellationToken);
            string state = PairingClient.RequiredString(status.RootElement, "status");
            if (state == "approved")
            {
                string token = PairingClient.RequiredString(status.RootElement, "token");
                if (token.Length != 64)
                    throw new NativeClientException("invalid_server_response",
                        "The receiver returned an invalid transfer grant.");
                return new TransferApproval(transferId, token, requestId);
            }
            if (state != "pending")
                throw new NativeClientException("invalid_server_response",
                    "The receiver returned an invalid transfer approval state.");
        }
        throw new NativeClientException("transfer_approval_expired",
            "The receiver did not approve the transfer before it expired.");
    }

    internal static async Task BestEffortCancelAsync(HttpClient client,
        TransferApproval approval, string outcome, CancellationToken cancellationToken,
        long elapsedMs = 0, double average = 0, double peak = 0)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"/native/v1/transfers/{approval.TransferId}/cancel");
            request.Headers.Add("X-Upload-Token", approval.Token);
            request.Headers.Add("X-Transfer-Outcome", outcome);
            // Milliseconds and integer bytes per second avoid locale-specific formatting.
            request.Headers.Add("X-LMT-Timing", FormattableString.Invariant(
                $"{elapsedMs},{(long)(average * 1_000_000)},{(long)(peak * 1_000_000)}"));
            using HttpResponseMessage _ = await client.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or
            TaskCanceledException)
        {
            // Cleanup is best effort and must not replace the transfer result.
        }
    }
}
