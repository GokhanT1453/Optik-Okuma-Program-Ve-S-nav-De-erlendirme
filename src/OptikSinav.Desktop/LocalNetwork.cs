using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OptikSinav.Desktop;

/// <summary>Telefonun bağlanacağı adres ve boş kapı bulma.</summary>
public static class LocalNetwork
{
    /// <summary>
    /// Bilgisayarın Wi-Fi / kablolu ağdaki adresi. Yalnızca ağ geçidi olan bağlantılara bakılır; sanal makine ağları
    /// (VirtualBox, WSL) telefondan erişilemediği için elenir. Ağa bağlı değilse null.
    /// </summary>
    public static IPAddress? Address() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(n => (Adapter: n, Ip: n.GetIPProperties()))
            .Where(x => x.Ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .OrderByDescending(x => x.Adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .SelectMany(x => x.Ip.UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

    /// <summary>İstenen kapı doluysa (ör. sunucu terminalden de açılmışsa) sıradaki boş kapı.</summary>
    public static int FreePort(int preferred)
    {
        var used = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        return Enumerable.Range(preferred, 50).First(p => !used.Contains(p));
    }
}
