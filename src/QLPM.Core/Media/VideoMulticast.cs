using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace QLPM.Core.Media;

/// <summary>
/// Khóa của một buổi chiếu multicast. Console tạo ngẫu nhiên mỗi buổi và gửi cho từng máy trong lệnh ký
/// present.start (đi qua kênh TLS), nên máy ngoài lớp không xem được và không ai chèn được khung giả.
/// </summary>
public sealed record MulticastKey(byte[] Key, byte[] Salt, byte[] StreamTag)
{
    public static MulticastKey New(string stream) => new(RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(4), Tag(stream));

    public static byte[] Tag(string stream) => SHA256.HashData(Encoding.UTF8.GetBytes(stream))[..8];
}

/// <summary>
/// Cắt khung H.264 thành gói UDP ≤ 1200 byte và ghép lại, mã hóa + xác thực từng gói bằng AES-256-GCM.
/// Đầu gói (24 byte, không mã hóa nhưng được xác thực):
/// "QV" | ver 1 | cờ (bit0 = khung khóa) | tag luồng 8 | số khung 4 | chỉ số mảnh 2 | số mảnh 2 | rộng 2 | cao 2.
/// Nonce = salt 4 | số khung 4 | chỉ số mảnh 2 | 00 00: không lặp trong một buổi (số khung tăng dần, khóa mới mỗi buổi).
/// </summary>
public static class VideoPackets
{
    public const int HeaderBytes = 24, TagBytes = 16, MaxPayload = 1150;
    public const int MaxChunks = 4096; // ~4.7 MB/khung: đủ cho khung khóa 4K
    private const byte Version = 1;

    public static List<byte[]> Split(EncodedFrame frame, uint seq, MulticastKey key)
    {
        int count = Math.Max(1, (frame.Data.Length + MaxPayload - 1) / MaxPayload);
        if (count > MaxChunks) throw new ArgumentException("Khung quá lớn.");
        var packets = new List<byte[]>(count);
        using var gcm = new AesGcm(key.Key, TagBytes);
        for (int i = 0; i < count; i++)
        {
            var chunk = frame.Data.AsSpan(i * MaxPayload, Math.Min(MaxPayload, frame.Data.Length - i * MaxPayload));
            var packet = new byte[HeaderBytes + chunk.Length + TagBytes];
            var h = packet.AsSpan(0, HeaderBytes);
            h[0] = (byte)'Q'; h[1] = (byte)'V'; h[2] = Version; h[3] = (byte)(frame.KeyFrame ? 1 : 0);
            key.StreamTag.CopyTo(h[4..12]);
            BinaryPrimitives.WriteUInt32BigEndian(h[12..], seq);
            BinaryPrimitives.WriteUInt16BigEndian(h[16..], (ushort)i);
            BinaryPrimitives.WriteUInt16BigEndian(h[18..], (ushort)count);
            BinaryPrimitives.WriteUInt16BigEndian(h[20..], (ushort)frame.Width);
            BinaryPrimitives.WriteUInt16BigEndian(h[22..], (ushort)frame.Height);
            gcm.Encrypt(Nonce(key.Salt, seq, (ushort)i), chunk, packet.AsSpan(HeaderBytes, chunk.Length),
                packet.AsSpan(HeaderBytes + chunk.Length, TagBytes), h);
            packets.Add(packet);
        }
        return packets;
    }

    private static byte[] Nonce(byte[] salt, uint seq, ushort chunk)
    {
        var n = new byte[12];
        salt.CopyTo(n, 0);
        BinaryPrimitives.WriteUInt32BigEndian(n.AsSpan(4), seq);
        BinaryPrimitives.WriteUInt16BigEndian(n.AsSpan(8), chunk);
        return n;
    }

    /// <summary>Một mảnh đã giải mã.</summary>
    public readonly record struct Chunk(uint Seq, int Index, int Count, bool KeyFrame, int Width, int Height, byte[] Data);

    /// <summary>Kiểm và giải mã một gói. Null nếu sai luồng, sai khóa, bị sửa hay hỏng.</summary>
    public static Chunk? Open(ReadOnlySpan<byte> packet, MulticastKey key, AesGcm gcm)
    {
        if (packet.Length < HeaderBytes + TagBytes + 1 || packet[0] != 'Q' || packet[1] != 'V' || packet[2] != Version) return null;
        var h = packet[..HeaderBytes];
        if (!h[4..12].SequenceEqual(key.StreamTag)) return null;
        uint seq = BinaryPrimitives.ReadUInt32BigEndian(h[12..]);
        int index = BinaryPrimitives.ReadUInt16BigEndian(h[16..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(h[18..]);
        if (count == 0 || count > MaxChunks || index >= count) return null;
        int len = packet.Length - HeaderBytes - TagBytes;
        if (len > MaxPayload) return null;
        var plain = new byte[len];
        try { gcm.Decrypt(Nonce(key.Salt, seq, (ushort)index), packet.Slice(HeaderBytes, len), packet.Slice(HeaderBytes + len, TagBytes), plain, h); }
        catch (CryptographicException) { return null; }
        return new Chunk(seq, index, count, (h[3] & 1) != 0, BinaryPrimitives.ReadUInt16BigEndian(h[20..]), BinaryPrimitives.ReadUInt16BigEndian(h[22..]), plain);
    }
}

/// <summary>Ghép mảnh thành khung. Khung chưa đủ mảnh mà đã có khung mới hơn hoàn chỉnh thì bỏ.</summary>
public sealed class VideoReassembler
{
    private sealed class Pending(int count, bool key, int w, int h)
    {
        public byte[]?[] Parts { get; } = new byte[]?[count];
        public int Received;
        public bool Key = key;
        public int Width = w, Height = h;
    }

    private readonly Dictionary<uint, Pending> _pending = [];
    private uint? _lastDone;

    /// <summary>Trả khung khi vừa đủ mảnh.</summary>
    public EncodedFrame? Add(VideoPackets.Chunk c)
    {
        if (_lastDone is { } done && (int)(c.Seq - done) <= 0) return null; // khung cũ hoặc trùng
        if (!_pending.TryGetValue(c.Seq, out var p))
        {
            if (_pending.Count > 64) _pending.Clear();
            _pending[c.Seq] = p = new Pending(c.Count, c.KeyFrame, c.Width, c.Height);
        }
        if (p.Parts.Length != c.Count || p.Parts[c.Index] is not null) return null;
        p.Parts[c.Index] = c.Data;
        if (++p.Received < c.Count) return null;

        _pending.Remove(c.Seq);
        foreach (var old in _pending.Keys.Where(k => (int)(k - c.Seq) < 0).ToList()) _pending.Remove(old);
        _lastDone = c.Seq;
        byte[] data = [.. p.Parts.SelectMany(x => x!)];
        return new EncodedFrame(data, p.Key, p.Width, p.Height, c.Seq);
    }
}

/// <summary>Gửi khung đã nén tới nhóm multicast (TTL mặc định 1: chỉ trong mạng LAN của phòng).</summary>
public sealed class MulticastVideoSender : IDisposable
{
    private readonly UdpClient _udp;
    private readonly IPEndPoint _group;
    private readonly MulticastKey _key;

    public MulticastVideoSender(IPEndPoint group, MulticastKey key, IPAddress? localInterface = null, int ttl = 1)
    {
        _group = group;
        _key = key;
        _udp = new UdpClient(AddressFamily.InterNetwork);
        _udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, Math.Clamp(ttl, 1, 32));
        _udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
        _udp.Client.SendBufferSize = 4 << 20;
        if (localInterface is not null && !localInterface.Equals(IPAddress.Any))
            _udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, localInterface.GetAddressBytes());
    }

    public long BytesSent { get; private set; }

    public async Task SendAsync(EncodedFrame frame, CancellationToken ct)
    {
        var packets = VideoPackets.Split(frame, (uint)frame.Sequence, _key);
        for (int i = 0; i < packets.Count; i++)
        {
            await _udp.SendAsync(packets[i], _group, ct).ConfigureAwait(false);
            BytesSent += packets[i].Length;
            if (i % 64 == 63) await Task.Yield(); // giãn cụm khung khóa lớn một chút
        }
    }

    public void Dispose() => _udp.Dispose();
}

/// <summary>Máy HS: nhận gói multicast của buổi chiếu, giải mã, ghép khung.</summary>
public sealed class MulticastVideoReceiver : IDisposable
{
    private readonly UdpClient _udp;
    private readonly MulticastKey _key;
    private readonly AesGcm _gcm;
    private readonly VideoReassembler _reassembler = new();

    /// <param name="localInterface">Card mạng nối tới GV (null = mặc định của hệ điều hành).</param>
    public MulticastVideoReceiver(IPEndPoint group, MulticastKey key, IPAddress? localInterface = null)
    {
        _key = key;
        _gcm = new AesGcm(key.Key, VideoPackets.TagBytes);
        _udp = new UdpClient(AddressFamily.InterNetwork);
        _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udp.Client.ReceiveBufferSize = 4 << 20;
        _udp.Client.Bind(new IPEndPoint(IPAddress.Any, group.Port));
        if (localInterface is not null && !localInterface.Equals(IPAddress.Any)) _udp.JoinMulticastGroup(group.Address, localInterface);
        else _udp.JoinMulticastGroup(group.Address);
    }

    public long PacketsReceived { get; private set; }
    public long PacketsRejected { get; private set; }

    public async Task RunAsync(Action<EncodedFrame> onFrame, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await _udp.ReceiveAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            var chunk = VideoPackets.Open(r.Buffer, _key, _gcm);
            if (chunk is null) { PacketsRejected++; continue; }
            PacketsReceived++;
            if (_reassembler.Add(chunk.Value) is { } frame) onFrame(frame);
        }
    }

    public void Dispose()
    {
        _udp.Dispose();
        _gcm.Dispose();
    }
}
