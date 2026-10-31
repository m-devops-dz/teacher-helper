using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TeacherHelper.Shared;

public static class NetUtil
{
    /// <summary>TcpClient.ConnectAsync without cancellation support (.NET 4.5): close the socket on timeout.</summary>
    public static async Task ConnectAsync(TcpClient tcp, IPAddress host, int port, TimeSpan timeout)
    {
        var connect = tcp.ConnectAsync(host, port);
        if (await Task.WhenAny(connect, Task.Delay(timeout)).ConfigureAwait(false) != connect)
        {
            tcp.Close();
            throw new TimeoutException($"Could not reach {host}:{port}");
        }
        await connect.ConfigureAwait(false);
    }

    /// <summary>Usable IPv4 addresses of this PC (up, not loopback, not link-local 169.254.x.x).</summary>
    public static IEnumerable<UnicastIPAddressInformation> LocalAddresses(bool withMask = false)
    {
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch { yield break; }

        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var u in nic.GetIPProperties().UnicastAddresses)
            {
                if (u.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = u.Address.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue;
                if (withMask && u.IPv4Mask is null) continue;
                yield return u;
            }
        }
    }
}
