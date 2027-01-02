using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Tv;

// Finds LG televisions on the home network and wakes them up.
public static class LgTvFinder
{
    private static readonly IPEndPoint DiscoveryAddress = new(IPAddress.Parse("239.255.255.250"), 1900);
    private static readonly TimeSpan DiscoveryTime = TimeSpan.FromSeconds(3);

    public static async Task<IReadOnlyList<string>> FindAddressesAsync(CancellationToken cancellationToken)
    {
        // A PC often has virtual networks as well, so every one is asked.
        IReadOnlyList<string>[] found = await Task.WhenAll(GetLocalNetworks().Select(network => AskNetworkAsync(network.Address, cancellationToken)));
        return found.SelectMany(addresses => addresses).Distinct().ToList();
    }

    // Empty when the television does not answer.
    public static async Task<string> ReadHardwareAddressAsync(string address, CancellationToken cancellationToken) =>
        await Task.Run(() =>
        {
            byte[] hardwareAddress = new byte[6];
            int length = hardwareAddress.Length;
            return IPAddress.TryParse(address, out IPAddress? parsed)
                && parsed.AddressFamily == AddressFamily.InterNetwork
                && SendARP(BitConverter.ToInt32(parsed.GetAddressBytes()), 0, hardwareAddress, ref length) == 0
                && length == 6
                ? Convert.ToHexString(hardwareAddress)
                : "";
        }, cancellationToken);

    // False when this PC itself is not on the network of the television, such as after losing Wi-Fi.
    public static bool IsOnSameNetwork(string address) =>
        !IPAddress.TryParse(address, out IPAddress? parsed)
        || parsed.AddressFamily != AddressFamily.InterNetwork
        || GetLocalNetworks().Any(network => network.Address.GetAddressBytes()
            .Zip(parsed.GetAddressBytes(), network.IPv4Mask.GetAddressBytes())
            .All(part => (part.First & part.Third) == (part.Second & part.Third)));

    public static async Task WakeAsync(string hardwareAddress, CancellationToken cancellationToken)
    {
        byte[] packet = BuildWakePacket(hardwareAddress);
        foreach (UnicastIPAddressInformation network in GetLocalNetworks())
        {
            try
            {
                using UdpClient client = new(new IPEndPoint(network.Address, 0)) { EnableBroadcast = true };
                await client.SendAsync(packet, new IPEndPoint(IPAddress.Broadcast, 9), cancellationToken);
                await client.SendAsync(packet, new IPEndPoint(GetBroadcastAddress(network), 9), cancellationToken);
            }
            catch (SocketException exception)
            {
                TansyWindowsLogger.Log($"LgTvFinder: could not wake the TV through {network.Address}: {exception.SocketErrorCode}");
            }
        }
    }

    public static byte[] BuildWakePacket(string hardwareAddress)
    {
        byte[] address = Convert.FromHexString(hardwareAddress);
        return [.. Enumerable.Repeat((byte)0xFF, 6), .. Enumerable.Repeat(address, 16).SelectMany(part => part)];
    }

    private static async Task<IReadOnlyList<string>> AskNetworkAsync(IPAddress localAddress, CancellationToken cancellationToken)
    {
        HashSet<string> addresses = [];
        using CancellationTokenSource timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeLimit.CancelAfter(DiscoveryTime);
        try
        {
            using UdpClient client = new(new IPEndPoint(localAddress, 0));
            byte[] question = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:lge-com:service:webos-second-screen:1\r\n\r\n");
            // Sent twice because these messages can get lost.
            await client.SendAsync(question, DiscoveryAddress, timeLimit.Token);
            await client.SendAsync(question, DiscoveryAddress, timeLimit.Token);
            while (true)
            {
                UdpReceiveResult reply = await client.ReceiveAsync(timeLimit.Token);
                if (Encoding.ASCII.GetString(reply.Buffer).Contains("webos", StringComparison.OrdinalIgnoreCase))
                {
                    addresses.Add(reply.RemoteEndPoint.Address.ToString());
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The time is up.
        }
        catch (SocketException exception)
        {
            TansyWindowsLogger.Log($"LgTvFinder: could not search through {localAddress}: {exception.SocketErrorCode}");
        }

        return addresses.ToList();
    }

    private static IReadOnlyList<UnicastIPAddressInformation> GetLocalNetworks() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
            .ToList();

    private static IPAddress GetBroadcastAddress(UnicastIPAddressInformation network)
    {
        byte[] address = network.Address.GetAddressBytes();
        byte[] mask = network.IPv4Mask.GetAddressBytes();
        return new IPAddress(address.Select((part, index) => (byte)(part | ~mask[index])).ToArray());
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(int destination, int source, byte[] hardwareAddress, ref int length);
}
