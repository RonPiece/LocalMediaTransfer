using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace LocalMediaTransfer.WindowsClient;

public sealed class PairingClient
{
    public async Task<DiscoveredReceiver> ProbeManualAsync(string address,
        int httpsPort, string environment, CancellationToken cancellationToken)
    {
        var provisional = new DiscoveredReceiver("", address, environment,
            address, httpsPort, "", new NativeCapability(1, false));
        string fingerprint = "";
        using HttpClient client = NativeSecurity.CreatePairingClient(
            provisional.HttpsBaseUri, value => fingerprint = value);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/native/v1/identity");
        using HttpResponseMessage response = await SendControlAsync(client, request,
            cancellationToken);
        using JsonDocument json = await ReadJsonAsync(response, cancellationToken);
        JsonElement root = json.RootElement;
        if (RequiredString(root, "environment") != environment)
            throw new NativeClientException("environment_mismatch",
                "The receiver belongs to a different application environment.");
        return provisional with
        {
            ServerId = RequiredString(root, "serverId"),
            AdvertisedCertificateFingerprint = fingerprint,
            NativeWindows = new NativeCapability(ReadProtocolVersion(root),
                root.TryGetProperty("pairingAvailable", out JsonElement available) &&
                available.ValueKind == JsonValueKind.True)
        };
    }

    public async Task<TrustedReceiver> VerifyReceiverAsync(TrustedReceiver receiver, CancellationToken cancellationToken, bool interactive = false)
    {
        using var client = NativeSecurity.CreatePinnedClient(receiver.HttpsBaseUri,
            receiver.CertificateFingerprint);
        using var identityRequest = new HttpRequestMessage(HttpMethod.Get, "/native/v1/identity");
        using var identityReply = await SendControlAsync(client, identityRequest, cancellationToken);
        using var identity = await ReadJsonAsync(identityReply, cancellationToken);
        var root = identity.RootElement;
        if (RequiredString(root, "environment") != receiver.Environment ||
            RequiredString(root, "serverId") != receiver.ServerId)
            throw new NativeClientException("receiver_identity_changed", "This is a different receiver. Pair again.");
        ReadProtocolVersion(root);

        using var verify = new HttpRequestMessage(HttpMethod.Post, "/verify_token");
        verify.Headers.Add("X-Upload-Token", receiver.Credential);
        if (interactive) verify.Headers.Add("X-LMT-Interactive", "connect");
        using var response = await SendControlAsync(client, verify, cancellationToken);
        using var verified = await ReadJsonAsync(response, cancellationToken);
        if (verified.RootElement.GetProperty("valid").GetBoolean() != true ||
            RequiredString(verified.RootElement, "scope") != "trusted" ||
            RequiredString(verified.RootElement, "environment") != receiver.Environment)
            throw new NativeClientException("credential_rejected", "This PC is no longer trusted. Pair again.");
        string? label = verified.RootElement.TryGetProperty("receiverName", out var name) &&
            name.ValueKind == JsonValueKind.String ? name.GetString()?.Trim() : null;
        return receiver with
        {
            Name = label is { Length: > 0 and <= 64 } && label.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.')
                ? label : receiver.Name,
            LastSeen = DateTimeOffset.UtcNow
        };
    }

    private static int ReadProtocolVersion(JsonElement identity)
    {
        if (!identity.TryGetProperty("protocolVersion", out var value) ||
            value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var version) || version != 1)
            throw new NativeClientException("unsupported_windows_version",
                "This receiver uses an incompatible Windows transfer protocol. Check for updates on both PCs.");
        return version;
    }

    public async Task<PairingSession> StartAsync(DiscoveredReceiver receiver,
        string clientId, string clientName, CancellationToken cancellationToken)
    {
        if (!receiver.SupportsNativeWindows)
            throw new NativeClientException("native_transfer_unavailable",
                "This receiver supports Browser transfer only.");
        string credential = NativeSecurity.GenerateHex(32);
        string nonce = NativeSecurity.GenerateHex(32);
        string observedFingerprint = "";
        using HttpClient client = NativeSecurity.CreatePairingClient(
            receiver.HttpsBaseUri, value => observedFingerprint = value);
        using HttpResponseMessage response = await PostControlAsync(client,
            "/native/v1/pairing/requests", new
            {
                protocolVersion = 1,
                environment = receiver.Environment,
                serverId = receiver.ServerId,
                clientId,
                clientName,
                clientNonce = nonce,
                credential
            }, cancellationToken);
        using JsonDocument json = await ReadJsonAsync(response, cancellationToken);
        string requestId = RequiredString(json.RootElement, "requestId");
        if (observedFingerprint.Length != 64 || requestId.Length != 32)
            throw new NativeClientException("pairing_identity_invalid",
                "The receiver pairing identity is invalid.");
        string code = NativeSecurity.ComputeSecurityCode(receiver.Environment,
            receiver.ServerId, observedFingerprint, clientId, nonce, requestId);
        return new PairingSession(receiver, clientId, credential, nonce,
            requestId, observedFingerprint, code);
    }

    public async Task ConfirmAsync(PairingSession session,
        CancellationToken cancellationToken)
    {
        using HttpClient client = NativeSecurity.CreatePinnedClient(
            session.Receiver.HttpsBaseUri, session.ObservedFingerprint);
        string proof = NativeSecurity.ComputeConfirmationProof(session.Credential,
            session.RequestId, session.ClientNonce);
        using HttpResponseMessage response = await PostControlAsync(client,
            $"/native/v1/pairing/requests/{session.RequestId}/confirm",
            new { proof }, cancellationToken);
        using JsonDocument _ = await ReadJsonAsync(response, cancellationToken);
    }

    public async Task<TrustedReceiver> WaitForApprovalAsync(PairingSession session,
        CancellationToken cancellationToken)
    {
        using HttpClient client = NativeSecurity.CreatePinnedClient(
            session.Receiver.HttpsBaseUri, session.ObservedFingerprint);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using HttpResponseMessage response = await PostControlAsync(client,
                $"/native/v1/pairing/requests/{session.RequestId}/status",
                new { clientId = session.ClientId, credential = session.Credential },
                cancellationToken);
            using JsonDocument json = await ReadJsonAsync(response, cancellationToken,
                allowForbidden: true);
            string status = RequiredString(json.RootElement, "status");
            if (status == "approved")
                return new TrustedReceiver(session.Receiver.ServerId,
                    session.Receiver.Name, session.Receiver.Environment,
                    session.Receiver.Address, session.Receiver.HttpsPort,
                    session.ObservedFingerprint, session.Credential,
                    DateTimeOffset.UtcNow);
            if (status == "denied")
                throw new NativeClientException("pairing_denied",
                    "The receiver declined the pairing request.");
            await Task.Delay(750, cancellationToken);
        }
        throw new NativeClientException("pairing_expired",
            "The pairing request expired. Open pairing on the receiver and try again.");
    }

    public async Task RejectAsync(PairingSession session,
        CancellationToken cancellationToken)
    {
        using HttpClient client = NativeSecurity.CreatePinnedClient(
            session.Receiver.HttpsBaseUri, session.ObservedFingerprint);
        using HttpRequestMessage request = new(HttpMethod.Delete,
            $"/native/v1/pairing/requests/{session.RequestId}");
        using HttpResponseMessage response = await SendControlAsync(client, request,
            cancellationToken);
        if (response.StatusCode != HttpStatusCode.NotFound)
            using (await ReadJsonAsync(response, cancellationToken)) { }
    }

    public async Task<bool> UnpairAsync(TrustedReceiver receiver,
        CancellationToken cancellationToken)
    {
        using HttpClient client = NativeSecurity.CreatePinnedClient(
            receiver.HttpsBaseUri, receiver.CertificateFingerprint);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            return await UnpairWithClientAsync(client, receiver, timeout.Token);
        }
        catch (OperationCanceledException exception) when (
            !cancellationToken.IsCancellationRequested)
        {
            throw new NativeClientException("unpair_timeout",
                "The receiver did not answer the unpair request.", true, exception);
        }
    }

    internal static async Task<bool> UnpairWithClientAsync(HttpClient client,
        TrustedReceiver receiver, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete,
            "/native/v1/devices/current");
        request.Headers.Add("X-Device-Credential", receiver.Credential);
        using HttpResponseMessage response = await SendControlAsync(client, request,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return false;
        using JsonDocument result = await ReadJsonAsync(response, cancellationToken);
        if (result.RootElement.ValueKind != JsonValueKind.Object ||
            !result.RootElement.TryGetProperty("ok", out var ok) ||
            ok.ValueKind != JsonValueKind.True ||
            RequiredString(result.RootElement, "status") != "unpaired")
            throw new NativeClientException("invalid_server_response",
                "The receiver did not confirm unpairing.");
        return true;
    }

    private static async Task<HttpResponseMessage> PostControlAsync(HttpClient client,
        string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
            { Content = JsonContent.Create(body) };
        return await SendControlAsync(client, request, cancellationToken);
    }

    internal static async Task<HttpResponseMessage> SendControlAsync(HttpClient client,
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            if (!IsRedirect(response.StatusCode)) return response;
            response.Dispose();
            throw RedirectError();
        }
        catch (HttpRequestException exception) when (
            exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw ResponseTooLarge(exception);
        }
    }

    internal static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response,
        CancellationToken cancellationToken, bool allowForbidden = false)
    {
        if (IsRedirect(response.StatusCode)) throw RedirectError();
        JsonDocument json;
        try
        {
            // Buffered requests already have the client's limit. This also bounds
            // acknowledgements read after a ResponseHeadersRead upload.
            await response.Content.LoadIntoBufferAsync(NativeSecurity.MaxControlResponseBytes)
                .WaitAsync(cancellationToken);
            using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
            json = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        }
        catch (HttpRequestException exception) when (
            exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw ResponseTooLarge(exception);
        }
        catch (JsonException exception)
        {
            throw new NativeClientException("invalid_server_response",
                "The receiver returned an invalid response.", false, exception);
        }
        if (json.RootElement.ValueKind != JsonValueKind.Object)
        {
            json.Dispose();
            throw new NativeClientException("invalid_server_response",
                "The receiver returned an invalid response.");
        }
        if (response.IsSuccessStatusCode ||
            (allowForbidden && response.StatusCode == HttpStatusCode.Forbidden)) return json;
        string code = json.RootElement.TryGetProperty("error", out JsonElement error) &&
            error.ValueKind == JsonValueKind.String
            ? error.GetString() ?? "receiver_error" : "receiver_error";
        string message = json.RootElement.TryGetProperty("message", out JsonElement text) &&
            text.ValueKind == JsonValueKind.String
            ? text.GetString() ?? "The receiver rejected the request."
            : "The receiver rejected the request.";
        bool retryable = json.RootElement.TryGetProperty("retryable", out JsonElement retry) &&
            retry.ValueKind == JsonValueKind.True;
        json.Dispose();
        TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta;
        throw new NativeClientException(code, message, retryable,
            statusCode: response.StatusCode, retryAfter: retryAfter);
    }

    private static bool IsRedirect(HttpStatusCode statusCode) => (int)statusCode is >= 300 and < 400;

    private static NativeClientException RedirectError() => new("receiver_redirect",
        "The receiver redirected the request. Check its HTTPS address and settings, then try again.");

    private static NativeClientException ResponseTooLarge(HttpRequestException exception) =>
        new("receiver_response_too_large",
            "The receiver sent an oversized response. Check the receiver address and try again.",
            false, exception);

    internal static string RequiredString(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrEmpty(value.GetString()))
            throw new NativeClientException("invalid_server_response",
                "The receiver returned an invalid response.");
        return value.GetString()!;
    }
}
