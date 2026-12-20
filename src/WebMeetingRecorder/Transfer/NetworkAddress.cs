using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace WebMeetingRecorder;

internal static class NetworkAddress
{
    /// <summary>LAN 内（プライベート・リンクローカル・ループバック）のアドレスか。</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;

        byte[] b = address.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>iPhone から届く可能性の高い自分の IPv4 アドレス（Wi-Fi を先頭に）。</summary>
    public static IReadOnlyList<IPAddress> GetCandidateIPv4()
    {
        string[] virtualWords = { "virtual", "hyper-v", "vmware", "virtualbox", "vethernet", "wsl", "loopback", "bluetooth" };

        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                     && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                     && !virtualWords.Any(w => n.Description.Contains(w, StringComparison.OrdinalIgnoreCase)
                                            || n.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Select(n => (Nic: n, Props: n.GetIPProperties()))
            .Where(x => x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                       && !g.Address.Equals(IPAddress.Any)))
            .OrderBy(x => x.Nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1)
            .SelectMany(x => x.Props.UnicastAddresses
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(u.Address))
                .Select(u => u.Address))
            .Distinct()
            .ToList();
    }
}
