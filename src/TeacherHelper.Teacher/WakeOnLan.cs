using System.Net;
using System.Net.Sockets;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Wake-on-LAN "magic packets" (6 × FF, then the MAC 16 times) to the switched-off PCs. Only PCs whose BIOS and
/// network card allow it wake up, and in practice only over a cable: Wi-Fi cards are off when the PC is.
/// </summary>
static class WakeOnLan
{
    /// <summary>Sends the packets for these MACs ("AA-BB-CC-DD-EE-FF"), three rounds; the number of valid MACs.</summary>
    public static async Task<int> WakeAsync(IEnumerable<string?> macs)
    {
        var packets = macs.Select(Packet).Where(p => p is not null).Select(p => p!).ToList();
        if (packets.Count == 0) return 0;
        var targets = ClassServer.BroadcastAddresses().Distinct().ToList();
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        for (int round = 0; round < 3; round++)
        {
            foreach (var packet in packets)
                foreach (var target in targets)
                    foreach (var port in new[] { 9, 7 })
                    {
                        try { await udp.SendAsync(packet, packet.Length, new IPEndPoint(target, port)).ConfigureAwait(false); }
                        catch { /* interface went down; ignore */ }
                    }
            await Task.Delay(300).ConfigureAwait(false);
        }
        Log.Info($"Wake-on-LAN sent to {packets.Count} PCs");
        return packets.Count;
    }

    static byte[]? Packet(string? mac)
    {
        var hex = (mac ?? "").Replace("-", "").Replace(":", "").Trim();
        if (hex.Length != 12 || hex.Trim('0').Length == 0) return null;
        var bytes = new byte[6];
        for (int i = 0; i < 6; i++)
            if (!byte.TryParse(hex.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out bytes[i])) return null;
        var packet = new byte[102];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int i = 1; i <= 16; i++) Buffer.BlockCopy(bytes, 0, packet, i * 6, 6);
        return packet;
    }
}
