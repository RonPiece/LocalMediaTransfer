using System.Net;
using System.Diagnostics;
using System.Text;
using LocalMediaTransfer.WindowsClient;

var tests = new (string Name, Func<Task> Run)[]
{
    ("security code test vector", SecurityCodeVector),
    ("chunk capacity bounds file size", ChunkCapacity),
    ("confirmation proof test vector", ConfirmationProofVector),
    ("manual address validation", ManualAddressValidation),
    ("discovery uses packet source address", DiscoverySourceAddress),
    ("discovery skips virtual adapters and shares physical scan budget", DiscoveryAdapterSelection),
    ("transfer source limits and stable IDs", TransferSourceValidation),
    ("maximum native selection uses bounded cancellable workers", BoundedNativeSelection),
    ("retry classification", RetryClassification),
    ("retry measurement", RetryMeasurement),
    ("invalid certificate pins fail before transport", InvalidCertificatePin),
    ("pinned TLS stalled body cancels", () => PinnedNetworkCancellation.RunAsync(false)),
    ("pinned TLS trickling body cancels", () => PinnedNetworkCancellation.RunAsync(true)),
    ("pairing reads a valid identity reply at the response limit", PairingNetworkResponses.CheckAtLimitAsync),
    ("manual pairing rejects an incompatible Windows protocol", () =>
        PairingNetworkResponses.CheckAsync("200 OK", "",
            """{"serverId":"fixture","environment":"test","protocolVersion":2,"pairingAvailable":true}""",
            "unsupported_windows_version", recoveryText: "Check for updates")),
    ("pairing bounds a declared oversized identity reply", () =>
        PairingNetworkResponses.CheckAsync("200 OK",
            $"Content-Length: {NativeSecurity.MaxControlResponseBytes + 1}\r\n", "",
            "receiver_response_too_large")),
    ("pairing bounds an oversized error reply without a length", () =>
        PairingNetworkResponses.CheckAsync("400 Bad Request", "",
            new string(' ', NativeSecurity.MaxControlResponseBytes + 1),
            "receiver_response_too_large")),
    ("pairing rejects a redirect as a receiver error", () =>
        PairingNetworkResponses.CheckAsync("307 Temporary Redirect",
            "Location: /moved\r\nContent-Length: 0\r\n", "", "receiver_redirect",
            startPairing: true)),
    ("invalid approval identifiers are typed errors", InvalidApprovalIdentifiers),
    ("authenticated unpair request", AuthenticatedUnpairRequest),
    ("outbound telemetry reports acknowledged speed and lifecycle", NativeTelemetryLifecycle),
    ("slow native chunks retain rate until acknowledgement freshness expires", NativeRateFreshness),
    ("missing or null receiver collections are typed corruption", InvalidTrustDocument),
    ("invalid sender identity requires explicit reset", InvalidClientIdentity)
};

if (OperatingSystem.IsWindows())
    tests = [.. tests, ("DPAPI trust persistence and corruption", TrustPersistence)];
else
    Console.WriteLine("SKIP Windows DPAPI round-trip requires Windows.");

int failed = 0;
foreach (var test in tests)
{
    try { await test.Run(); Console.WriteLine($"PASS {test.Name}"); }
    catch (Exception exception)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {test.Name}: {exception.Message}");
    }
}
Console.WriteLine($"WindowsClient tests: {tests.Length - failed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static Task ChunkCapacity()
{
    Assert(NativeTransferClient.MaximumFileBytes(8 * 1024 * 1024) == 83_886_080_000L,
        "Native chunk capacity is incorrect.");
    Assert(NativeTransferClient.MaximumFileBytes(4 * 1024 * 1024) == 41_943_040_000L,
        "Compatibility chunk capacity is incorrect.");
    Assert(NativeTransferClient.MaximumFileBytes(16 * 1024 * 1024) == 100L * 1024 * 1024 * 1024,
        "Server byte limit must also apply.");
    return Task.CompletedTask;
}

static async Task NativeTelemetryLifecycle()
{
    var requests = new List<(string Path, string Body, string Credential)>();
    var firstSpeed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var client = new HttpClient(new CallbackHandler(request =>
    {
        Assert(request.Headers.GetValues("X-Transfer-Id").Single() == "session", "Telemetry omitted its transfer ID.");
        string body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        requests.Add((request.RequestUri!.AbsolutePath, body,
            request.Headers.GetValues("X-Upload-Token").Single()));
        if (request.RequestUri.AbsolutePath == "/client_metrics" &&
            body.Contains("12500000", StringComparison.Ordinal)) firstSpeed.TrySetResult();
        return new HttpResponseMessage(HttpStatusCode.Accepted);
    })) { BaseAddress = new Uri("https://127.0.0.1:8443") };
    var telemetry = new NativeTransferTelemetry(client, new TransferApproval("session", "transfer-grant"), "win-session");
    await telemetry.StartAsync();
    telemetry.RecordCurrentMediaRate(12.5);
    await firstSpeed.Task.WaitAsync(TimeSpan.FromSeconds(2));
    await telemetry.FinishAsync("transfer_completed");

    Assert(requests.Count >= 4, "Telemetry omitted a lifecycle or speed message.");
    Assert(requests.All(request => request.Credential == "transfer-grant"),
        "Telemetry did not use the approved transfer grant.");
    Assert(requests[0].Path == "/client_log" &&
        requests[0].Body.Contains("transfer_started", StringComparison.Ordinal),
        "Telemetry did not begin the receiver session.");
    Assert(requests.Any(request => request.Path == "/client_metrics" &&
        request.Body.Contains("12500000", StringComparison.Ordinal)),
        "Telemetry did not report the acknowledged decimal byte rate.");
    Assert(requests[^2].Path == "/client_metrics" &&
        requests[^2].Body.Contains("\"bytesPerSecond\":0", StringComparison.Ordinal),
        "Telemetry did not clear the receiver speed.");
    Assert(requests[^1].Path == "/client_log" &&
        requests[^1].Body.Contains("transfer_completed", StringComparison.Ordinal),
        "Telemetry did not end the receiver session.");
}

static Task NativeRateFreshness()
{
    const long origin = 1_000_000;
    static long At(double seconds) => origin + (long)(seconds * Stopwatch.Frequency);
    var rate = new NativeTransferRateTracker(At(0));
    rate.Acknowledge(1_000_000, At(1));
    Assert(Math.Abs(rate.CurrentMBps(At(2)) - 1.0) < 0.01,
        "First acknowledged chunk did not establish a decimal media rate.");
    Assert(rate.CurrentMBps(At(6)) > 0,
        "A slow chunk was shown as stalled after only five seconds.");
    rate.Acknowledge(8 * 1024 * 1024, At(9));
    Assert(Math.Abs(rate.CurrentMBps(At(10)) - 1.6777216) < 0.01,
        "A sparse acknowledgement did not use the five-second rolling media window.");
    Assert(rate.CurrentMBps(At(18)) > 0 && rate.CurrentMBps(At(20)) == 0,
        "A slow acknowledged rate did not expire on its adaptive lease.");
    return Task.CompletedTask;
}

static Task SecurityCodeVector()
{
    string code = NativeSecurity.ComputeSecurityCode("production",
        "0123456789abcdef0123456789abcdef", new string('a', 64),
        "11111111-2222-3333-4444-555555555555", new string('b', 64),
        new string('c', 32));
    Assert(code == "5681 8092", "Security code does not match the protocol vector.");
    return Task.CompletedTask;
}

static Task ConfirmationProofVector()
{
    string proof = NativeSecurity.ComputeConfirmationProof(new string('d', 64),
        new string('c', 32), new string('b', 64));
    Assert(proof == "84eeb362e92a5f153a21acbc835d3d7f6b10223563fe58f7d7f85016e6c1d942",
        "Confirmation proof does not match the protocol vector.");
    return Task.CompletedTask;
}

static Task ManualAddressValidation()
{
    Assert(DiscoveryClient.TryParseManualAddress("192.168.1.24:9443", 8443,
        out string address, out int port) && address == "192.168.1.24" && port == 9443,
        "Private IPv4 address was rejected.");
    Assert(!DiscoveryClient.TryParseManualAddress("8.8.8.8", 8443, out _, out _),
        "Public address was accepted.");
    Assert(!DiscoveryClient.TryParseManualAddress("127.0.0.1", 8443, out _, out _),
        "Loopback address was accepted.");
    Assert(!DiscoveryClient.TryParseManualAddress("https://example.com", 8443,
        out _, out _), "DNS host was accepted.");
    return Task.CompletedTask;
}

static Task DiscoverySourceAddress()
{
    byte[] packet = Encoding.UTF8.GetBytes("""
        {"type":"lmt-discovery-response","version":2,
         "serverId":"server-a","name":"Office PC","environment":"production",
         "httpsPort":8443,"certificateFingerprint":"ignored-address-field",
         "capabilities":{"nativeWindowsTransfer":{"version":1,"pairingAvailable":true}}}
        """);
    DiscoveredReceiver? receiver = DiscoveryClient.ParseResponse(packet,
        IPAddress.Parse("10.1.2.3"), "production");
    Assert(receiver?.Address == "10.1.2.3", "Packet source was not used as endpoint.");
    Assert(receiver?.NativeWindows?.PairingAvailable == true, "Capability was not parsed.");
    Assert(DiscoveryClient.ParseResponse(packet, IPAddress.Parse("203.0.113.4"),
        "production") is null, "Public discovery response was accepted.");
    return Task.CompletedTask;
}

static Task DiscoveryAdapterSelection()
{
    Assert(!DiscoveryClient.ShouldScanInterface(
        System.Net.NetworkInformation.NetworkInterfaceType.Ethernet,
        "Tailscale", "Tailscale Tunnel"),
        "Named virtual adapter was eligible for LAN discovery.");
    Assert(DiscoveryClient.ShouldScanInterface(
        System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211,
        "Wi-Fi", "Physical wireless adapter"),
        "Physical Wi-Fi adapter was excluded from LAN discovery.");

    var destinations = DiscoveryClient.EnumerateDestinations([
        new DiscoveryClient.DiscoverySubnet(
            IPAddress.Parse("169.254.83.107"), IPAddress.Parse("255.255.0.0"),
            System.Net.NetworkInformation.NetworkInterfaceType.Ethernet,
            "Tailscale", "Tailscale Tunnel", false),
        new DiscoveryClient.DiscoverySubnet(
            IPAddress.Parse("192.168.50.20"), IPAddress.Parse("255.255.255.0"),
            System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211,
            "Wi-Fi", "Physical wireless adapter", true),
        new DiscoveryClient.DiscoverySubnet(
            IPAddress.Parse("10.10.10.20"), IPAddress.Parse("255.255.255.0"),
            System.Net.NetworkInformation.NetworkInterfaceType.Ethernet,
            "Ethernet", "Physical ethernet adapter", true)
    ]);
    Assert(destinations.Any(address => address.ToString().StartsWith("192.168.50.")),
        "Wi-Fi subnet was not scanned.");
    Assert(destinations.Any(address => address.ToString().StartsWith("10.10.10.")),
        "Ethernet subnet was starved by the shared discovery cap.");
    Assert(destinations.All(address => !address.ToString().StartsWith("169.254.")),
        "Excluded virtual subnet consumed discovery destinations.");
    Assert(destinations.Count <= 1024, "Discovery exceeded its global safety cap.");
    return Task.CompletedTask;
}

static Task TransferSourceValidation()
{
    string root = CreateTestRoot();
    try
    {
        string path = Path.Combine(root, "sample.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        string session = "win-" + new string('a', 32);
        IReadOnlyList<TransferSource> first = NativeTransferClient.PrepareFiles([path], session);
        Assert(first.Count == 1 && first[0].FileId.StartsWith(session + "-"),
            "File ID is not scoped to the client session.");
        var second = NativeTransferClient.PrepareFiles([path], "win-" + new string('b', 32));
        var combined = NativeTransferClient.BindSelection([first[0], second[0]]);
        var retry = NativeTransferClient.BindSelection(combined);
        Assert(combined[0].FileId[..36] == combined[1].FileId[..36] &&
            combined[0].FileId != combined[1].FileId && retry[0].FileId[..36] != combined[0].FileId[..36],
            "Multiple picker batches need a single fresh transfer session per send.");
        string empty = Path.Combine(root, "empty.bin");
        File.WriteAllBytes(empty, []);
        AssertThrows<NativeClientException>(() =>
            NativeTransferClient.PrepareFiles([empty], session));
    }
    finally { SafeDelete(root); }
    return Task.CompletedTask;
}

static async Task BoundedNativeSelection()
{
    string root = CreateTestRoot();
    try
    {
        string[] paths = Enumerable.Range(0, 1_000).Select(index =>
            Path.Combine(root, $"file-{index:D4}.bin")).ToArray();
        foreach (string path in paths) File.WriteAllBytes(path, [1]);
        string session = "win-" + new string('d', 32);
        Assert(NativeTransferClient.PrepareFiles(paths, session).Count == 1_000,
            "Maximum supported selection was rejected.");
        AssertThrows<NativeClientException>(() => NativeTransferClient.PrepareFiles(
            paths.Concat([Path.Combine(root, "extra.bin")]), session));

        int active = 0, peak = 0, completed = 0;
        var selected = Enumerable.Range(0, 1_000).ToArray();
        await BoundedWorkerPool.RunAsync(selected, 6, async (_, _, token) =>
        {
            int count = Interlocked.Increment(ref active);
            lock (selected) peak = Math.Max(peak, count);
            try
            {
                await Task.Delay(1, token);
                Interlocked.Increment(ref completed);
            }
            finally { Interlocked.Decrement(ref active); }
        }, _ => true, CancellationToken.None);
        Assert(completed == 1_000 && peak <= 6,
            "Maximum selection exceeded six active workers or lost work.");

        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int dispatched = 0;
        Task run = BoundedWorkerPool.RunAsync(selected, 6, async (_, _, token) =>
        {
            if (Interlocked.Increment(ref dispatched) == 6) started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        }, _ => false, cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        try
        {
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("Cancelled worker pool completed successfully.");
        }
        catch (OperationCanceledException) { }
        Assert(dispatched <= 6, "Cancellation still dispatched unbounded work.");
    }
    finally { SafeDelete(root); }
}

static async Task RetryMeasurement()
{
    string root = CreateTestRoot();
    try
    {
        string path = Path.Combine(root, "sample.bin");
        await File.WriteAllBytesAsync(path, new byte[6]);
        int attempts = 0;
        using var client = new HttpClient(new CallbackHandler(_ =>
            new HttpResponseMessage(++attempts == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            { Content = new StringContent("{}") })) { BaseAddress = new Uri("https://test.invalid") };
        long acknowledged = 0;
        var measurements = new UploadMeasurements(bytes => acknowledged += bytes);
        await NativeUploadWorker.UploadFileAsync(client, new TransferApproval("test", "test"),
            new TransferSource("item", path, "sample.bin", 6), 4, false, measurements, CancellationToken.None);
        var stats = measurements.Snapshot();
        Assert(attempts == 3 && stats.Retries == 1 && stats.Chunks == 2 && acknowledged == 6 &&
            stats.AcknowledgedBytes == 6 && stats.LastHttpStatus == 200,
            "A retry must not inflate acknowledged chunks or bytes.");
    }
    finally { SafeDelete(root); }
}

static Task RetryClassification()
{
    Assert(NativeTransferClient.IsRetryableStatus(HttpStatusCode.ServiceUnavailable),
        "503 must be retryable.");
    Assert(NativeTransferClient.IsRetryableStatus(HttpStatusCode.TooManyRequests),
        "429 must be retryable.");
    Assert(!NativeTransferClient.IsRetryableStatus(HttpStatusCode.Unauthorized),
        "401 must not be retried as a network failure.");
    Assert(!NativeTransferClient.IsRetryableStatus(HttpStatusCode.Conflict),
        "409 must not be retried generically.");
    Assert(NativeTransferClient.IsSessionFatal(new NativeClientException(
        "Unauthorized", "Rejected", statusCode: HttpStatusCode.Unauthorized)),
        "Authentication failure must end the transfer session.");
    Assert(!NativeTransferClient.IsSessionFatal(new NativeClientException(
        "filename_conflict", "Conflict", statusCode: HttpStatusCode.Conflict)),
        "Filename conflict must remain a per-file result.");
    return Task.CompletedTask;
}

static Task InvalidCertificatePin()
{
    AssertThrows<ArgumentException>(() => NativeSecurity.CreatePinnedClient(
        new Uri("https://192.168.1.20:8443"), new string('z', 64)));
    return Task.CompletedTask;
}

static async Task InvalidApprovalIdentifiers()
{
    using var client = new HttpClient(new StubHandler(new HttpResponseMessage(
        HttpStatusCode.Accepted)
    {
        Content = new StringContent("{\"requestId\":\"short\",\"transferId\":\"short\"}",
            Encoding.UTF8, "application/json")
    })) { BaseAddress = new Uri("https://192.168.1.20:8443") };
    var receiver = new TrustedReceiver("server", "Receiver", "test", "192.168.1.20",
        8443, new string('a', 64), new string('b', 64), DateTimeOffset.UtcNow);
    var source = new TransferSource("win-" + new string('c', 32) + "-file",
        "unused", "sample.bin", 1);
    try
    {
        await NativeTransferAuthorization.RequestApprovalAsync(client, receiver,
            "win-" + new string('c', 32), [source], true, CancellationToken.None);
    }
    catch (NativeClientException exception) when (exception.Code == "invalid_server_response")
    {
        return;
    }
    throw new InvalidOperationException("Invalid approval IDs did not produce a typed error.");
}

static async Task AuthenticatedUnpairRequest()
{
    var receiver = new TrustedReceiver("server", "Receiver", "test", "192.168.1.20",
        8443, new string('a', 64), new string('b', 64), DateTimeOffset.UtcNow);
    HttpMethod? observedMethod = null;
    string? observedPath = null;
    string? observedCredential = null;
    using (var client = new HttpClient(new CallbackHandler(request =>
    {
        observedMethod = request.Method;
        observedPath = request.RequestUri?.AbsolutePath;
        observedCredential = request.Headers.TryGetValues(
            "X-Device-Credential", out var values) ? values.Single() : null;
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"ok\":true,\"status\":\"unpaired\"}",
                Encoding.UTF8, "application/json")
        };
    })) { BaseAddress = receiver.HttpsBaseUri })
    {
        Assert(await PairingClient.UnpairWithClientAsync(client, receiver,
            CancellationToken.None), "Successful remote unpair was not reported.");
    }
    Assert(observedMethod == HttpMethod.Delete &&
        observedPath == "/native/v1/devices/current",
        "Unpair did not use the scoped DELETE endpoint.");
    Assert(observedCredential == receiver.Credential,
        "Unpair did not authenticate with the trusted-device credential.");

    using var rejectedClient = new HttpClient(new CallbackHandler(_ =>
        new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("{\"error\":\"credential_rejected\"}",
                Encoding.UTF8, "application/json")
        })) { BaseAddress = receiver.HttpsBaseUri };
    Assert(!await PairingClient.UnpairWithClientAsync(rejectedClient, receiver,
        CancellationToken.None),
        "An already-revoked credential was not treated as remotely absent.");
    using var malformedClient = new HttpClient(new CallbackHandler(_ =>
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        })) { BaseAddress = receiver.HttpsBaseUri };
    try
    {
        await PairingClient.UnpairWithClientAsync(malformedClient, receiver, CancellationToken.None);
        throw new InvalidOperationException("Missing unpair acknowledgement was accepted.");
    }
    catch (NativeClientException exception) when (exception.Code == "invalid_server_response") { }
}

static Task TrustPersistence()
{
    string root = CreateTestRoot();
    try
    {
        var store = new TrustedReceiverStore(root, "test");
        var receiver = new TrustedReceiver("server", "Receiver", "test", "10.0.0.2",
            18443, new string('a', 64), new string('b', 64), DateTimeOffset.UtcNow);
        store.Upsert(receiver);
        TrustedReceiver loaded = store.Load().Single();
        Assert(loaded.Credential == receiver.Credential, "DPAPI credential did not round-trip.");
        string json = Directory.GetFiles(root, "trusted-windows-receivers.json").Single();
        Assert(!File.ReadAllText(json).Contains(receiver.Credential, StringComparison.Ordinal),
            "Credential was stored in plaintext.");
        File.WriteAllText(json, "{not-json");
        AssertThrows<NativeClientException>(() => store.Load());
    }
    finally { SafeDelete(root); }
    return Task.CompletedTask;
}

static Task InvalidTrustDocument()
{
    string root = CreateTestRoot();
    try
    {
        var store = new TrustedReceiverStore(root, "test");
        string path = Path.Combine(root, "trusted-windows-receivers.json");
        foreach (string document in new[]
        {
            """{"Version":1,"Environment":"test"}""",
            """{"Version":1,"Environment":"test","Receivers":null}""",
            """{"Version":1,"Environment":"test","Receivers":[null]}"""
        })
        {
            File.WriteAllText(path, document);
            try
            {
                store.Load();
                throw new InvalidOperationException("Invalid receiver collection was accepted.");
            }
            catch (NativeClientException exception) when (exception.Code == "trust_store_corrupt") { }
        }
        store.ClearAfterUserConfirmation();
        Assert(store.Load().Count == 0, "Clearing invalid trust did not recover the store.");
    }
    finally { SafeDelete(root); }
    return Task.CompletedTask;
}

static Task InvalidClientIdentity()
{
    string root = CreateTestRoot();
    try
    {
        var store = new ClientIdentityStore(root);
        string firstId = store.LoadOrCreate();
        Assert(store.LoadOrCreate() == firstId && store.ResetInvalid() == firstId,
            "A valid identity changed.");
        string path = Path.Combine(root, "windows-client-id.txt");
        File.WriteAllText(path, "damaged identity");
        try
        {
            store.LoadOrCreate();
            throw new InvalidOperationException("Invalid sender identity was accepted.");
        }
        catch (NativeClientException exception) when (exception.Code == "client_identity_corrupt") { }
        Assert(File.ReadAllText(path) == "damaged identity",
            "The invalid identity changed before confirmation.");

        string repaired = store.ResetInvalid();
        Assert(Guid.TryParse(repaired, out _) && repaired != firstId &&
            new ClientIdentityStore(root).LoadOrCreate() == repaired,
            "The repaired sender identity did not persist.");
        Assert(Directory.GetFiles(root).Length == 1, "An identity temporary file was left behind.");
    }
    finally { SafeDelete(root); }
    return Task.CompletedTask;
}

static string CreateTestRoot()
{
    string root = Path.Combine(Path.GetTempPath(), "LocalMediaTransfer.Tests",
        Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    return root;
}

static void SafeDelete(string path)
{
    string allowed = Path.GetFullPath(Path.Combine(Path.GetTempPath(),
        "LocalMediaTransfer.Tests")) + Path.DirectorySeparatorChar;
    string resolved = Path.GetFullPath(path);
    if (!resolved.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Unsafe test cleanup path.");
    for (int attempt = 0; attempt < 4; attempt++)
    {
        try { if (Directory.Exists(resolved)) Directory.Delete(resolved, true); return; }
        catch (IOException) when (attempt < 3) { Thread.Sleep(50); }
    }
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void AssertThrows<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

sealed class StubHandler(HttpResponseMessage response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken) => Task.FromResult(response);
}

sealed class CallbackHandler(
    Func<HttpRequestMessage, HttpResponseMessage> callback) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken) => Task.FromResult(callback(request));
}
