using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace WalkieTalkie;

public readonly record struct Packet(Guid Sender, string Name, byte Type, ReadOnlyMemory<byte> Payload, IPAddress From);

/// <summary>
/// LAN transport: UDP broadcast to every local subnet. No server, no setup.
/// Packet: "WTK1" | type(1) | senderId(16) | seq(4, LE) | nameLen(1) | name(UTF-8) | payload
/// </summary>
public sealed class Network : IDisposable
{
    public const byte TypeAudio = 1, TypeEnd = 2, TypeHello = 3, TypeBuzz = 4;
    const int HeaderLen = 26;
    static readonly byte[] Magic = "WTK1"u8.ToArray();

    readonly UdpClient udp;
    readonly int port;
    readonly byte[] idBytes;
    readonly CancellationTokenSource cts = new();
    readonly Dictionary<Guid, uint> lastSeq = new();
    volatile IPEndPoint[] targets = Array.Empty<IPEndPoint>();
    int seq;

    public Guid Id { get; } = Guid.NewGuid();
    public volatile string Name;
    public event Action<Packet>? PacketReceived;

    public Network(int port, string name)
    {
        this.port = port;
        Name = name;
        idBytes = Id.ToByteArray();

        udp = new UdpClient(AddressFamily.InterNetwork);
        // Stop Windows from raising WSAECONNRESET on UDP sockets after an ICMP "port unreachable".
        const int SIO_UDP_CONNRESET = -1744830452;
        try { udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); } catch { }
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        udp.EnableBroadcast = true;

        RefreshTargets();
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
        _ = Task.Run(ReceiveLoop);
    }

    void OnAddressChanged(object? s, EventArgs e) => RefreshTargets();

    /// <summary>Work out the broadcast address of every active IPv4 network.</summary>
    public void RefreshTargets()
    {
        var list = new List<IPEndPoint>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask?.GetAddressBytes();
                    if (mask is null || mask.Length != 4 || mask.All(b => b == 0)) continue;
                    var bc = new byte[4];
                    for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                    list.Add(new IPEndPoint(new IPAddress(bc), port));
                }
            }
        }
        catch { }
        if (list.Count == 0) list.Add(new IPEndPoint(IPAddress.Broadcast, port));
        targets = list.DistinctBy(e => e.ToString()).ToArray();
    }

    public void Send(byte type, ReadOnlySpan<byte> payload = default)
    {
        var name = Encoding.UTF8.GetBytes(Name);
        if (name.Length > 64) name = name[..64];

        var buf = new byte[HeaderLen + name.Length + payload.Length];
        Magic.CopyTo(buf, 0);
        buf[4] = type;
        idBytes.CopyTo(buf, 5);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(21), (uint)Interlocked.Increment(ref seq));
        buf[25] = (byte)name.Length;
        name.CopyTo(buf, HeaderLen);
        payload.CopyTo(buf.AsSpan(HeaderLen + name.Length));

        foreach (var t in targets)
        {
            try { udp.Send(buf, buf.Length, t); } catch { /* network down, etc. */ }
        }
    }

    async Task ReceiveLoop()
    {
        while (!cts.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(cts.Token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            var d = r.Buffer;
            if (d.Length < HeaderLen || !d.AsSpan(0, 4).SequenceEqual(Magic)) continue;
            var sender = new Guid(d.AsSpan(5, 16));
            if (sender == Id) continue; // our own broadcast

            uint s = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(21));
            // Drop duplicates (same packet arriving via two subnets) and stale reordered packets.
            lock (lastSeq)
            {
                if (lastSeq.TryGetValue(sender, out var last) && s <= last && last - s < 10_000) continue;
                lastSeq[sender] = s;
            }

            int nameLen = d[25];
            if (HeaderLen + nameLen > d.Length) continue;
            string name = Encoding.UTF8.GetString(d, HeaderLen, nameLen);

            try
            {
                PacketReceived?.Invoke(new Packet(sender, name, d[4],
                    d.AsMemory(HeaderLen + nameLen), r.RemoteEndPoint.Address));
            }
            catch { }
        }
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        cts.Cancel();
        udp.Dispose();
    }
}
