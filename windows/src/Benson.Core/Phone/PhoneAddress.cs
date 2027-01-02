using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Benson.Core.Phone;

/// <summary>Where a phone on the same wifi finds this computer.</summary>
public static class PhoneAddress
{
    /// <summary>The address on the network that leads out, as a number: every phone understands it. Null without a network.</summary>
    public static IPAddress? OnThisNetwork()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(static n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Select(static n => (Net: n, About: n.GetIPProperties()))
                .SelectMany(static n => n.About.UnicastAddresses.Select(a => (n.Net, a.Address, LeadsOut: n.About.GatewayAddresses.Any(static g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))))
                .Where(static a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsHome(a.Address))
                .OrderByDescending(static a => a.LeadsOut).ThenByDescending(static a => a.Net.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                .Select(static a => a.Address).FirstOrDefault();
        }
        catch (NetworkInformationException) { return null; }
    }

    /// <summary>An address that a home or office network gives out. Not Tailscale's, and not one the computer gave itself.</summary>
    private static bool IsHome(IPAddress address) => PhoneServer.IsNear(address) && !IPAddress.IsLoopback(address) && address.GetAddressBytes()[0] is not (100 or 169);
}
