using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace LabMonitor.Server.Tests.TestSupport;

/// <summary>Minimal clamd speaking the z-command protocol on a Unix socket.</summary>
public sealed class FakeClamd : IAsyncDisposable
{
    private readonly Socket _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    public string Path { get; }
    public string Version { get; set; } = "ClamAV 1.4.2/27471/Fri Dec 11 08:21:01 2026";
    public string ScanReply { get; set; } = "stream: OK";
    public long BytesReceived { get; private set; }
    public int Scans { get; private set; }

    public FakeClamd()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lm-clamd-" + Guid.NewGuid().ToString("N")[..12] + ".sock");
        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(Path));
        _listener.Listen(8);
        _loop = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try { client = await _listener.AcceptAsync(_stop.Token); }
            catch (Exception) { return; }
            using (client)
            await using (var stream = new NetworkStream(client))
            {
                var command = new List<byte>();
                var one = new byte[1];
                while (await stream.ReadAsync(one) == 1 && one[0] != 0) command.Add(one[0]);
                var name = Encoding.ASCII.GetString(command.ToArray());
                if (name == "zVERSION") await stream.WriteAsync(Encoding.ASCII.GetBytes(Version + "\0"));
                else if (name == "zINSTREAM")
                {
                    Scans++;
                    var length = new byte[4];
                    while (true)
                    {
                        await stream.ReadExactlyAsync(length);
                        var size = BinaryPrimitives.ReadUInt32BigEndian(length);
                        if (size == 0) break;
                        var body = new byte[size];
                        await stream.ReadExactlyAsync(body);
                        BytesReceived += size;
                    }
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(ScanReply + "\0"));
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Dispose();
        try { await _loop; } catch (Exception) { }
        File.Delete(Path);
    }
}

/// <summary>Smallest PE image the verifier and inspector accept: x64, no sections, no signature.</summary>
public static class TestPe
{
    public static byte[] Unsigned(int size = 1024, byte fill = 0)
    {
        var image = new byte[size];
        Array.Fill(image, fill, 0x200, size - 0x200);
        image[0] = (byte)'M';
        image[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x3C), 0x40);
        "PE\0\0"u8.CopyTo(image.AsSpan(0x40));
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x44), 0x8664);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x54), 240);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x58), 0x20b);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x58 + 108), 16);
        return image;
    }
}
