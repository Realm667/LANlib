using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace LANlib;

public record FoundServer(string Name, Connection Server);

public static class LanDiscovery
{
    const int Port = 8743;
    const string Query = "LANlib/1?";
    const string Reply = "LANlib/1!";

    static bool Local(IPAddress address) => address.GetAddressBytes() is
        [127, ..] or [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [169, 254, ..];

    // Only the datagram source is used as the address. A reply is a hint, never a TLS trust decision.
    internal static async Task Answer(UdpClient socket, string fingerprint, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var request = await socket.ReceiveAsync(stop);
            if (!Local(request.RemoteEndPoint.Address) || request.Buffer.Length != Query.Length + 32) continue;
            var text = Encoding.ASCII.GetString(request.Buffer);
            if (!text.StartsWith(Query, StringComparison.Ordinal)) continue;
            var nonce = text[Query.Length..];
            if (!nonce.All(char.IsAsciiHexDigit)) continue;
            var response = Encoding.UTF8.GetBytes($"{Reply}{nonce} {fingerprint} {Environment.MachineName}");
            try { await socket.SendAsync(response, request.RemoteEndPoint, stop); }
            catch (SocketException) { }
        }
    }

    public static async Task Advertise(string fingerprint, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, Port));
                    await Answer(socket, fingerprint, stop);
                }
                catch (SocketException e)
                {
                    Console.Error.WriteLine("LAN-Suche · " + e.Message);
                    await Task.Delay(TimeSpan.FromSeconds(15), stop);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static IEnumerable<(IPAddress source, IPAddress destination)> Routes()
    {
        yield return (IPAddress.Loopback, IPAddress.Loopback);
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType is
                NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
            {
                var ip = unicast.Address;
                if (ip.AddressFamily != AddressFamily.InterNetwork || !Local(ip) || unicast.PrefixLength is < 8 or > 30) continue;
                var mask = unicast.IPv4Mask.GetAddressBytes();
                var bytes = ip.GetAddressBytes();
                for (int i = 0; i < bytes.Length; i++) bytes[i] |= (byte)~mask[i];
                yield return (ip, new IPAddress(bytes));
            }
        }
    }

    internal static async Task<FoundServer[]> Search(IPAddress source, IPAddress destination, int port, CancellationToken stop)
    {
        var found = new Dictionary<string, FoundServer>();
        try
        {
            using var socket = new UdpClient(new IPEndPoint(source, 0)) { EnableBroadcast = true, Ttl = 1 };
            string nonce = Guid.NewGuid().ToString("N");
            await socket.SendAsync(Encoding.ASCII.GetBytes(Query + nonce), new IPEndPoint(destination, port), stop);
            while (!stop.IsCancellationRequested && found.Count < 32)
            {
                var reply = await socket.ReceiveAsync(stop);
                if (reply.RemoteEndPoint.Port != port || !Local(reply.RemoteEndPoint.Address) ||
                    reply.Buffer.Length > 256) continue;
                var fields = Encoding.UTF8.GetString(reply.Buffer).Split(' ', 3);
                if (fields.Length != 3 || fields[0] != Reply + nonce || fields[1].Length != 64 ||
                    !fields[1].All(char.IsAsciiHexDigit) || fields[2].Length is 0 or > 63 ||
                    !fields[2].All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')) continue;
                string address = $"https://{reply.RemoteEndPoint}/";
                found[address] = new(fields[2], new Connection(address, fields[1]));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (SocketException) { } // Other interfaces and manual configuration remain available.
        return found.Values.ToArray();
    }

    public static async Task<FoundServer[]> Find()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
        var results = await Task.WhenAll(Routes().Distinct().Select(route =>
            Search(route.source, route.destination, Port, timeout.Token)));
        return results.SelectMany(s => s).DistinctBy(s => s.Server.Fingerprint).OrderBy(s => s.Name).ToArray();
    }
}
