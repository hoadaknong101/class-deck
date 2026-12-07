using System.Net.NetworkInformation;

namespace QLPM.Core.Net;

public static class NetworkInfo
{
    /// <summary>MAC của card Ethernet/Wi-Fi vật lý đang có địa chỉ IPv4 (bỏ card ảo Hyper-V/VPN/loopback).</summary>
    public static IReadOnlyList<string> GetPhysicalMacAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)
                .Where(n => !LooksVirtual(n.Description) && !LooksVirtual(n.Name))
                .Where(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
                .Select(n => n.GetPhysicalAddress().GetAddressBytes())
                .Where(b => b.Length == 6)
                .Select(b => WakeOnLan.FormatMac(b))
                .Distinct()
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    internal static bool LooksVirtual(string s) =>
        s.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
        s.Contains("VPN", StringComparison.OrdinalIgnoreCase) ||
        s.Contains("TAP", StringComparison.Ordinal) ||
        s.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
        s.Contains("vEthernet", StringComparison.OrdinalIgnoreCase);
}
