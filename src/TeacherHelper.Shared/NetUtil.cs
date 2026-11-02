using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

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

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    const uint HANDLE_FLAG_INHERIT = 1;

    /// <summary>
    /// .NET Framework sockets are inheritable: every ffmpeg (and a restarted copy of the program) started with
    /// UseShellExecute = false got a copy of the listening socket and kept the port taken after we closed it.
    /// </summary>
    public static void NoInherit(Socket socket)
    {
        try { SetHandleInformation(socket.Handle, HANDLE_FLAG_INHERIT, 0); }
        catch { /* best effort */ }
    }

    /// <summary>A started TCP listener on every address whose socket child processes do not inherit.</summary>
    public static TcpListener Listen(int port)
    {
        var listener = new TcpListener(IPAddress.Any, port);
        NoInherit(listener.Server);
        listener.Start();
        return listener;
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
