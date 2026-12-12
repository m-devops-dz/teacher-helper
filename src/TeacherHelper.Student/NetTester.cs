using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// The teacher's "network test" page. Multicast: count the test stream that reaches this PC. TCP: echo a few bytes
/// (response time), receive as fast as the teacher sends (download), then send as fast as possible (upload; the
/// teacher measures that one). Runs on a worker thread; only this PC's own result is returned.
/// </summary>
static class NetTester
{
    public static Task<NetTestResultPayload> RunAsync(NetTestPayload test, IPAddress? teacher) => Task.Run(() =>
    {
        var result = new NetTestResultPayload { Id = test.Id, Mode = test.Mode };
        try
        {
            if (test.Mode == NetTestMode.Tcp)
            {
                var host = IPAddress.TryParse(test.Host, out var h) ? h : teacher ?? throw new InvalidOperationException(L.T("عنوان الأستاذ غير معروف"));
                Tcp(test, host, result);
            }
            else
            {
                Multicast(test, result);
            }
            result.Ok = result.Bytes > 0;
            if (!result.Ok) result.Error ??= L.T("لم تصل أي بيانات");
        }
        catch (Exception ex)
        {
            Log.Info($"Network test ({test.Mode}) failed: {ex.Message}");
            result.Ok = false;
            result.Error = ex.Message;
        }
        Log.Info($"Network test ({test.Mode}): {result.Bytes} bytes in {result.Millis} ms, {result.Packets} packets");
        return result;
    });

    static void Multicast(NetTestPayload test, NetTestResultPayload result)
    {
        var group = IPAddress.Parse(test.Group);
        using var udp = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = false };
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.ReceiveBufferSize = 2 * 1024 * 1024;
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, test.Port));
        int joined = 0;
        foreach (var address in NetUtil.LocalAddresses())
        {
            try
            {
                udp.JoinMulticastGroup(group, address.Address);
                joined++;
            }
            catch (SocketException) { }
        }
        if (joined == 0) udp.JoinMulticastGroup(group);
        udp.Client.ReceiveTimeout = 500;

        int id = NetTestPacket.IdHash(test.Id);
        var limit = TimeSpan.FromSeconds(Math.Max(1, test.Seconds) + 8); // the teacher waits ~1.5 s before sending
        var clock = Stopwatch.StartNew();
        long first = -1, last = 0;
        var from = new IPEndPoint(IPAddress.Any, 0);
        while (clock.Elapsed < limit)
        {
            byte[] data;
            try
            {
                data = udp.Receive(ref from);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
            {
                continue;
            }
            if (data.Length < NetTestPacket.HeaderSize || data[0] != 'T' || data[1] != 'H' || data[2] != 'N' || data[3] != 'T') continue;
            if (BitConverter.ToInt32(data, 4) != id) continue;
            if (BitConverter.ToInt64(data, 8) < 0) break; // end of the test
            long now = clock.ElapsedMilliseconds;
            if (first < 0) first = now;
            last = now;
            result.Packets++;
            result.Bytes += data.Length;
        }
        result.Millis = first < 0 ? 0 : last - first;
        if (result.Bytes == 0) result.Error = L.T("لم يصل البث المتعدد إلى هذا الحاسوب");
    }

    static void Tcp(NetTestPayload test, IPAddress teacher, NetTestResultPayload result)
    {
        using var tcp = new TcpClient(AddressFamily.InterNetwork)
        {
            NoDelay = true, ReceiveBufferSize = 256 * 1024, SendBufferSize = 256 * 1024,
            ReceiveTimeout = 15000, SendTimeout = 15000,
        };
        NetUtil.ConnectAsync(tcp, teacher, test.Port, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        var stream = tcp.GetStream();
        var hello = Encoding.ASCII.GetBytes(test.Token + "\n");
        stream.Write(hello, 0, hello.Length);

        // Response time: echo each 'P' until 'D' (start of the download).
        while (true)
        {
            int b = stream.ReadByte();
            if (b < 0) throw new EndOfStreamException(L.T("انقطع الاتصال"));
            if (b == 'D') break;
            stream.WriteByte((byte)b);
        }

        // Download: until the teacher closes its side.
        var buffer = new byte[64 * 1024];
        var clock = new Stopwatch();
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (!clock.IsRunning) clock.Start();
            result.Bytes += n;
        }
        result.Millis = clock.ElapsedMilliseconds;

        // Upload: as fast as possible for the same time; the teacher measures.
        var upload = Stopwatch.StartNew();
        while (upload.Elapsed.TotalSeconds < Math.Max(1, test.Seconds))
            stream.Write(buffer, 0, buffer.Length);
        tcp.Client.Shutdown(SocketShutdown.Send);
        // Wait for the teacher to finish reading (it closes the connection).
        try { while (stream.Read(buffer, 0, buffer.Length) > 0) { } } catch (IOException) { }
    }
}
