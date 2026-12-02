using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

internal static class ControlResponseServer
{
    public static async Task RunAsync(IPAddress address, string response,
        Func<IPEndPoint, CancellationToken, Task> check)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow.AddMinutes(10));
        using var certificate = new X509Certificate2(ephemeral.Export(X509ContentType.Pfx));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener = new TcpListener(address, 0);
        listener.Start();
        Task serve = ServeAsync();
        try
        {
            await check((IPEndPoint)listener.LocalEndpoint, timeout.Token).WaitAsync(timeout.Token);
        }
        finally
        {
            timeout.Cancel();
            try { await serve; }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        }

        async Task ServeAsync()
        {
            using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
            using var tls = new SslStream(socket.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                { ServerCertificate = certificate }, timeout.Token);
            using var reader = new StreamReader(tls, Encoding.ASCII, leaveOpen: true);
            string? line;
            do { line = await reader.ReadLineAsync(timeout.Token); }
            while (!string.IsNullOrEmpty(line));
            await tls.WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token);
            await tls.ShutdownAsync();
        }
    }
}
