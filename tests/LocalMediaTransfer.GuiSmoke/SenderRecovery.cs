using System.Net;
using System.Net.NetworkInformation;
using System.Windows.Automation;

internal static class SenderRecovery
{
    private const string ScanLabel = "Scan for nearby Windows receivers";

    public static async Task CheckAsync(IntPtr window, string runtimeRoot)
    {
        var app = AutomationElement.FromHandle(window);
        string data = Directory.CreateDirectory(Path.Combine(runtimeRoot, "windows-client")).FullName;
        string identity = Path.Combine(data, "windows-client-id.txt");
        string trust = Path.Combine(data, "trusted-windows-receivers.json");

        File.WriteAllText(identity, "damaged identity");
        File.WriteAllText(trust, """{"Version":1,"Environment":"test","Receivers":[]}""");
        await SelectPageAsync("Send");
        var reset = await FindAsync("Reset sender identity", enabled: true);
        await FindAsync(ScanLabel, enabled: false);
        if (File.ReadAllText(identity) != "damaged identity" || !File.Exists(trust))
            throw new InvalidOperationException("Opening Send changed saved state before confirmation.");

        Invoke(reset);
        await FindAsync("Reset sender identity?");
        Invoke(await FindAsync("Reset Identity", enabled: true));
        await FindAsync(ScanLabel, enabled: true);
        string repaired = File.ReadAllText(identity);
        if (!Guid.TryParse(repaired, out _) || File.Exists(trust))
            throw new InvalidOperationException("Reset did not replace the identity and clear saved trust.");
        Console.WriteLine("Send recovered a damaged identity after confirmation.");

        await SelectPageAsync("Receive");
        await WaitUntilAsync(() => Find(ScanLabel) is null);
        File.WriteAllText(trust, """{"Version":1,"Environment":"test","Receivers":null}""");
        await SelectPageAsync("Send");
        await FindAsync(ScanLabel, enabled: false);
        Invoke(await FindAsync("Clear corrupt saved trust", enabled: true));
        await FindAsync(ScanLabel, enabled: true);
        if (File.Exists(trust) || File.ReadAllText(identity) != repaired)
            throw new InvalidOperationException("Clearing corrupt trust did not preserve the repaired identity.");
        Console.WriteLine("Send recovered a null receiver collection.");

        IPAddress? localAddress = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Select(entry => entry.Address)
            .FirstOrDefault(IsPrivateIpv4);
        if (localAddress is null)
        {
            Console.WriteLine("SKIP manual receiver probe requires a private IPv4 address.");
        }
        else
        {
            await ControlResponseServer.RunAsync(localAddress,
                "HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n" + new string(' ', 17 * 1024),
                async (endpoint, _) =>
                {
                    const string manualLabel = "Enter receiver IPv4 address manually";
                    Invoke(await FindAsync(manualLabel, enabled: true));
                    var input = await FindAsync("Receiver private IPv4 address");
                    ((ValuePattern)input.GetCurrentPattern(ValuePattern.Pattern))
                        .SetValue($"{endpoint.Address}:{endpoint.Port}");
                    Invoke(await FindAsync("Continue", enabled: true));
                    await FindAsync("The receiver sent an oversized response. Check the receiver address and try again.");
                    await FindAsync(manualLabel, enabled: true);
                });
            Console.WriteLine("Send displayed an oversized reply error and allowed another attempt.");
        }

        async Task SelectPageAsync(string name)
        {
            var item = await FindAsync(name);
            if (item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern))
                ((SelectionItemPattern)pattern).Select();
            else
                Invoke(item);
        }

        AutomationElement? Find(string name, bool? enabled = null)
        {
            Condition condition = new PropertyCondition(AutomationElement.NameProperty, name);
            if (enabled is not null)
                condition = new AndCondition(condition,
                    new PropertyCondition(AutomationElement.IsEnabledProperty, enabled.Value));
            return app.FindFirst(TreeScope.Descendants, condition);
        }

        async Task<AutomationElement> FindAsync(string name, bool? enabled = null)
        {
            AutomationElement? found = null;
            await WaitUntilAsync(() => (found = Find(name, enabled)) is not null);
            return found!;
        }
    }

    private static void Invoke(AutomationElement element) =>
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    private static bool IsPrivateIpv4(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _] or [169, 254, _, _];

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        do
        {
            if (condition()) return;
            await Task.Delay(150);
        }
        while (DateTime.UtcNow < deadline);
        throw new InvalidOperationException("The Send page did not reach the expected UI state.");
    }
}
