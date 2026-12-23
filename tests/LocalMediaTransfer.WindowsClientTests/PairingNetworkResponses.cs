using System.Net;
using LocalMediaTransfer.WindowsClient;

internal static class PairingNetworkResponses
{
    public static Task CheckAtLimitAsync()
    {
        const string identity = """{"serverId":"fixture","environment":"test","protocolVersion":1,"pairingAvailable":true}""";
        string body = identity.PadRight(NativeSecurity.MaxControlResponseBytes);
        return ControlResponseServer.RunAsync(IPAddress.Loopback,
            $"HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n{body}",
            async (endpoint, cancellationToken) =>
            {
                var receiver = await new PairingClient().ProbeManualAsync(
                    endpoint.Address.ToString(), endpoint.Port, "test", cancellationToken);
                if (receiver.ServerId != "fixture" || receiver.NativeWindows?.PairingAvailable != true)
                    throw new InvalidOperationException("The complete identity reply was not read.");
            });
    }

    public static Task CheckAsync(string status, string headers, string body,
        string expectedCode, bool startPairing = false, string recoveryText = "try again") =>
        ControlResponseServer.RunAsync(IPAddress.Loopback,
            $"HTTP/1.1 {status}\r\n{headers}Connection: close\r\n\r\n{body}",
            async (endpoint, cancellationToken) =>
            {
                try
                {
                    var client = new PairingClient();
                    string address = endpoint.Address.ToString();
                    if (startPairing)
                    {
                        var receiver = new DiscoveredReceiver("fixture", "Fixture", "test",
                            address, endpoint.Port, "", new NativeCapability(1, true));
                        await client.StartAsync(receiver, Guid.NewGuid().ToString("D"),
                            "Test sender", cancellationToken);
                    }
                    else
                    {
                        await client.ProbeManualAsync(address, endpoint.Port,
                            "test", cancellationToken);
                    }
                    throw new InvalidOperationException("The invalid receiver response was accepted.");
                }
                catch (NativeClientException exception) when (exception.Code == expectedCode)
                {
                    if (!exception.Message.Contains(recoveryText, StringComparison.Ordinal))
                        throw new InvalidOperationException("The sender error omitted the expected recovery action.");
                }
            });
}
