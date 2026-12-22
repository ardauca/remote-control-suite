using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteAgent.Core;

public static class SystemInfoHelper
{
    public static string GetOsDescription()
    {
        return $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";
    }

    public static string GetMdnsHostLabel()
    {
        var raw = (Environment.MachineName ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(raw))
        {
            return "remote-pc";
        }

        var sb = new StringBuilder(raw.Length);
        bool lastWasDash = false;

        foreach (char c in raw)
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                sb.Append(c);
                lastWasDash = false;
            }
            else if (!lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        var label = sb.ToString().Trim('-');
        if (label.Length > 63)
        {
            label = label[..63].TrimEnd('-');
        }

        return string.IsNullOrEmpty(label) ? "remote-pc" : label;
    }

    public static string GetMdnsHostname()
    {
        return $"{GetMdnsHostLabel()}.local";
    }

    public static string GetPermanentUrl(int port)
    {
        return $"http://{GetMdnsHostname()}:{port}";
    }

    public static List<string> GetLocalIpAddresses()
    {
        var candidates = new List<(string Ip, int Priority)>();
        try
        {
            foreach (var netInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (netInterface.OperationalStatus != OperationalStatus.Up ||
                    netInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    netInterface.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties ipProps;
                try
                {
                    ipProps = netInterface.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                bool hasIpv4Gateway = ipProps.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                int typeScore = netInterface.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Ethernet => 0,
                    NetworkInterfaceType.GigabitEthernet => 0,
                    NetworkInterfaceType.Wireless80211 => 1,
                    _ => 5
                };

                int priority = (hasIpv4Gateway ? 0 : 10) + typeScore;

                foreach (var addr in ipProps.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    var bytes = addr.Address.GetAddressBytes();
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254))
                    {
                        continue;
                    }

                    var ipStr = addr.Address.ToString();
                    if (!candidates.Any(c => c.Ip == ipStr))
                    {
                        candidates.Add((ipStr, priority));
                    }
                }
            }
        }
        catch
        {
            // Fallback below
        }

        var ips = candidates
            .OrderBy(c => c.Priority)
            .Select(c => c.Ip)
            .ToList();

        if (ips.Count == 0)
        {
            ips.Add("127.0.0.1");
        }

        return ips;
    }

    public static List<string> GetCapabilities()
    {
        return new List<string>
        {
            "system.status",
            "system.heartbeat",
            "mouse.control",
            "input.mouse",
            "keyboard.control",
            "input.keyboard",
            "media.control",
            "volume.control",
            "power.control"
        };
    }
}
