using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RemoteAgent.Core;

namespace RemoteAgent.Network;

/// <summary>
/// Minimal, zero-dependency RFC 6762 mDNS responder for &lt;hostname&gt;.local A records.
/// Ensures iPhone Safari/PWA can always reach this host via a permanent .local address
/// even when DHCP rotates the PC's IPv4 address.
/// </summary>
public sealed class MdnsResponderService : BackgroundService
{
    private const int MdnsPort = 5353;
    private const ushort TypeA = 1;
    private const ushort TypeAny = 255;
    private const ushort ClassIn = 0x0001;
    private const ushort ClassInCacheFlush = 0x8001;
    private const ushort QuBit = 0x8000;
    private const uint StandardTtlSeconds = 120;
    private const uint LegacyUnicastTtlSeconds = 10;

    private static readonly IPAddress MdnsMulticastAddress = IPAddress.Parse("224.0.0.251");
    private static readonly IPEndPoint MdnsMulticastEndPoint = new(MdnsMulticastAddress, MdnsPort);

    private readonly ILogger<MdnsResponderService> _logger;
    private readonly string _hostLabel;
    private readonly string _hostname;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly object _membershipLock = new();
    private readonly HashSet<string> _joinedInterfaces = new(StringComparer.Ordinal);
    private readonly object _debounceLock = new();

    private Socket? _socket;
    private CancellationTokenSource? _debounceCts;
    private CancellationToken _stoppingToken;
    private List<IPAddress> _lastAnnouncedIps = new();
    private bool _subscribed;

    public MdnsResponderService(ILogger<MdnsResponderService> logger)
    {
        _logger = logger;
        _hostLabel = SystemInfoHelper.GetMdnsHostLabel();
        _hostname = SystemInfoHelper.GetMdnsHostname();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;

        try
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            _socket = socket;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "mDNS responder could not bind UDP port {Port}. Discovery via {Hostname} will rely on OS mDNS.", MdnsPort, _hostname);
            return;
        }

        UpdateMulticastMemberships();

        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        _subscribed = true;

        _logger.LogInformation("mDNS responder active for {Hostname} (UDP {Multicast}:{Port}).", _hostname, MdnsMulticastAddress, MdnsPort);

        // Send two proactive unsolicited announcements on startup
        _ = SendAnnouncementsAsync(2, stoppingToken);

        var buffer = new byte[4096];
        EndPoint remoteAny = new IPEndPoint(IPAddress.Any, 0);

        while (!stoppingToken.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, remoteAny, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                _logger.LogDebug(ex, "mDNS receive error; continuing.");
                try
                {
                    await Task.Delay(250, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                continue;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Unexpected mDNS receive error; continuing.");
                continue;
            }

            if (result.ReceivedBytes < 12 || result.RemoteEndPoint is not IPEndPoint remoteEp)
            {
                continue;
            }

            try
            {
                await HandlePacketAsync(buffer.AsMemory(0, result.ReceivedBytes), remoteEp, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to handle mDNS packet from {Remote}.", remoteEp);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_subscribed)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            _subscribed = false;
        }

        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }

        // Send RFC 6762 goodbye (TTL = 0) before shutting down socket
        try
        {
            var ipsToWithdraw = _lastAnnouncedIps.Count > 0 ? _lastAnnouncedIps : GetCurrentLanIpv4s();
            if (_socket != null && ipsToWithdraw.Count > 0)
            {
                var goodbyePacket = BuildMulticastResponse(ipsToWithdraw, ttl: 0);
                await SendMulticastAsync(goodbyePacket, ipsToWithdraw, cancellationToken);
            }
        }
        catch
        {
            // Ignore shutdown errors
        }

        await base.StopAsync(cancellationToken);

        try
        {
            _socket?.Dispose();
            _socket = null;
        }
        catch
        {
            // Ignore
        }

        _sendLock.Dispose();
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (_stoppingToken.IsCancellationRequested)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = CancellationTokenSource.CreateLinkedTokenSource(_stoppingToken);
            cts = _debounceCts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, cts.Token);
                UpdateMulticastMemberships();
                await SendAnnouncementsAsync(2, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Debounced or stopping
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error refreshing mDNS after network change.");
            }
        });
    }

    private void UpdateMulticastMemberships()
    {
        var socket = _socket;
        if (socket == null)
        {
            return;
        }

        var currentIps = GetCurrentLanIpv4s();
        var currentSet = new HashSet<string>(currentIps.Select(ip => ip.ToString()), StringComparer.Ordinal);

        lock (_membershipLock)
        {
            // Drop stale memberships
            foreach (var oldIpStr in _joinedInterfaces.ToList())
            {
                if (!currentSet.Contains(oldIpStr))
                {
                    if (IPAddress.TryParse(oldIpStr, out var oldIp))
                    {
                        try
                        {
                            socket.SetSocketOption(
                                SocketOptionLevel.IP,
                                SocketOptionName.DropMembership,
                                new MulticastOption(MdnsMulticastAddress, oldIp));
                        }
                        catch
                        {
                            // Ignore if interface already went down
                        }
                    }
                    _joinedInterfaces.Remove(oldIpStr);
                }
            }

            // Join new interfaces
            foreach (var ip in currentIps)
            {
                var ipStr = ip.ToString();
                if (_joinedInterfaces.Contains(ipStr))
                {
                    continue;
                }

                try
                {
                    socket.SetSocketOption(
                        SocketOptionLevel.IP,
                        SocketOptionName.AddMembership,
                        new MulticastOption(MdnsMulticastAddress, ip));
                    _joinedInterfaces.Add(ipStr);
                    _logger.LogInformation("mDNS joined multicast group on interface {Ip} for {Hostname}.", ipStr, _hostname);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "mDNS failed to join multicast group on interface {Ip}.", ipStr);
                }
            }
        }
    }

    private async Task SendAnnouncementsAsync(int count, CancellationToken ct)
    {
        for (int i = 0; i < count && !ct.IsCancellationRequested; i++)
        {
            var ips = GetCurrentLanIpv4s();
            if (ips.Count > 0)
            {
                _lastAnnouncedIps = ips;
                var packet = BuildMulticastResponse(ips, StandardTtlSeconds);
                await SendMulticastAsync(packet, ips, ct);
            }

            if (i + 1 < count)
            {
                await Task.Delay(1000, ct);
            }
        }
    }

    private async Task HandlePacketAsync(ReadOnlyMemory<byte> packetMemory, IPEndPoint remoteEp, CancellationToken ct)
    {
        var data = packetMemory.Span;
        ushort txId = ReadUInt16BigEndian(data, 0);
        ushort flags = ReadUInt16BigEndian(data, 2);
        ushort qdCount = ReadUInt16BigEndian(data, 4);

        // Ignore responses (QR bit set) or packets without questions
        if ((flags & 0x8000) != 0 || qdCount == 0)
        {
            return;
        }

        int offset = 12;
        bool matched = false;
        bool requestUnicast = false;
        ushort matchedQType = TypeA;
        ushort matchedQClass = ClassIn;

        for (int i = 0; i < qdCount; i++)
        {
            if (!TryReadDnsName(data, ref offset, out var qName))
            {
                return;
            }

            if (offset + 4 > data.Length)
            {
                return;
            }

            ushort qType = ReadUInt16BigEndian(data, offset);
            ushort qClass = ReadUInt16BigEndian(data, offset + 2);
            offset += 4;

            if (qName.Equals(_hostname, StringComparison.OrdinalIgnoreCase) &&
                (qType == TypeA || qType == TypeAny))
            {
                matched = true;
                matchedQType = qType;
                matchedQClass = (ushort)(qClass & 0x7FFF);
                if ((qClass & QuBit) != 0)
                {
                    requestUnicast = true;
                }
            }
        }

        if (!matched)
        {
            return;
        }

        var ips = GetCurrentLanIpv4s();
        if (ips.Count == 0)
        {
            return;
        }

        _lastAnnouncedIps = ips;

        if (remoteEp.Port != MdnsPort)
        {
            // Legacy unicast query (e.g., Resolve-DnsName or simple DNS client)
            var legacyPacket = BuildLegacyUnicastResponse(txId, matchedQType, matchedQClass, ips, LegacyUnicastTtlSeconds);
            await SendUnicastAsync(legacyPacket, remoteEp, ct);
        }
        else
        {
            // Standard mDNS query
            var mdnsPacket = BuildMulticastResponse(ips, StandardTtlSeconds);
            if (requestUnicast)
            {
                await SendUnicastAsync(mdnsPacket, remoteEp, ct);
            }
            await SendMulticastAsync(mdnsPacket, ips, ct);
        }
    }

    private async Task SendUnicastAsync(byte[] packet, IPEndPoint target, CancellationToken ct)
    {
        var socket = _socket;
        if (socket == null)
        {
            return;
        }

        await _sendLock.WaitAsync(ct);
        try
        {
            await socket.SendToAsync(packet, SocketFlags.None, target, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task SendMulticastAsync(byte[] packet, List<IPAddress> interfaces, CancellationToken ct)
    {
        var socket = _socket;
        if (socket == null)
        {
            return;
        }

        await _sendLock.WaitAsync(ct);
        try
        {
            foreach (var localIp in interfaces)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, localIp.GetAddressBytes());
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                    await socket.SendToAsync(packet, SocketFlags.None, MdnsMulticastEndPoint, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "mDNS multicast send failed on {Ip}.", localIp);
                }
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private byte[] BuildLegacyUnicastResponse(ushort txId, ushort qType, ushort qClass, List<IPAddress> ips, uint ttl)
    {
        using var ms = new MemoryStream(128);
        WriteUInt16BigEndian(ms, txId);
        WriteUInt16BigEndian(ms, 0x8400); // Response + Authoritative Answer
        WriteUInt16BigEndian(ms, 1);      // QDCOUNT = 1
        WriteUInt16BigEndian(ms, (ushort)ips.Count); // ANCOUNT
        WriteUInt16BigEndian(ms, 0);      // NSCOUNT
        WriteUInt16BigEndian(ms, 0);      // ARCOUNT

        // Question at offset 12
        WriteHostname(ms);
        WriteUInt16BigEndian(ms, qType);
        WriteUInt16BigEndian(ms, qClass == 0 ? ClassIn : qClass);

        // Answer records pointing back to offset 12
        foreach (var ip in ips)
        {
            ms.WriteByte(0xC0);
            ms.WriteByte(0x0C);
            WriteUInt16BigEndian(ms, TypeA);
            WriteUInt16BigEndian(ms, ClassIn); // No cache-flush for legacy unicast
            WriteUInt32BigEndian(ms, ttl);
            WriteUInt16BigEndian(ms, 4);
            ms.Write(ip.GetAddressBytes(), 0, 4);
        }

        return ms.ToArray();
    }

    private byte[] BuildMulticastResponse(List<IPAddress> ips, uint ttl)
    {
        using var ms = new MemoryStream(128);
        WriteUInt16BigEndian(ms, 0x0000); // Standard mDNS Transaction ID = 0
        WriteUInt16BigEndian(ms, 0x8400); // Response + Authoritative Answer
        WriteUInt16BigEndian(ms, 0);      // QDCOUNT = 0
        WriteUInt16BigEndian(ms, (ushort)ips.Count); // ANCOUNT
        WriteUInt16BigEndian(ms, 0);      // NSCOUNT
        WriteUInt16BigEndian(ms, 0);      // ARCOUNT

        for (int i = 0; i < ips.Count; i++)
        {
            if (i == 0)
            {
                WriteHostname(ms); // Starts at offset 12
            }
            else
            {
                ms.WriteByte(0xC0);
                ms.WriteByte(0x0C);
            }

            WriteUInt16BigEndian(ms, TypeA);
            WriteUInt16BigEndian(ms, ClassInCacheFlush);
            WriteUInt32BigEndian(ms, ttl);
            WriteUInt16BigEndian(ms, 4);
            ms.Write(ips[i].GetAddressBytes(), 0, 4);
        }

        return ms.ToArray();
    }

    private void WriteHostname(Stream stream)
    {
        var labelBytes = Encoding.ASCII.GetBytes(_hostLabel);
        stream.WriteByte((byte)labelBytes.Length);
        stream.Write(labelBytes, 0, labelBytes.Length);

        stream.WriteByte(5);
        stream.Write("local"u8);

        stream.WriteByte(0);
    }

    private static List<IPAddress> GetCurrentLanIpv4s()
    {
        var result = new List<IPAddress>();
        foreach (var ipStr in SystemInfoHelper.GetLocalIpAddresses())
        {
            if (IPAddress.TryParse(ipStr, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = ip.GetAddressBytes();
                if (bytes[0] != 127 && !(bytes[0] == 169 && bytes[1] == 254))
                {
                    result.Add(ip);
                }
            }
        }
        return result;
    }

    private static bool TryReadDnsName(ReadOnlySpan<byte> data, ref int offset, out string name)
    {
        var sb = new StringBuilder();
        int currentOffset = offset;
        int endOffset = offset;
        bool jumped = false;
        int jumps = 0;

        while (true)
        {
            if (currentOffset >= data.Length)
            {
                name = string.Empty;
                return false;
            }

            byte len = data[currentOffset];
            if (len == 0)
            {
                if (!jumped)
                {
                    endOffset = currentOffset + 1;
                }
                break;
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (currentOffset + 1 >= data.Length || ++jumps > 16)
                {
                    name = string.Empty;
                    return false;
                }

                int pointer = ((len & 0x3F) << 8) | data[currentOffset + 1];
                if (pointer >= data.Length)
                {
                    name = string.Empty;
                    return false;
                }

                if (!jumped)
                {
                    endOffset = currentOffset + 2;
                    jumped = true;
                }

                currentOffset = pointer;
                continue;
            }

            if ((len & 0xC0) != 0)
            {
                // Reserved label type
                name = string.Empty;
                return false;
            }

            currentOffset++;
            if (currentOffset + len > data.Length)
            {
                name = string.Empty;
                return false;
            }

            if (sb.Length > 0)
            {
                sb.Append('.');
            }

            sb.Append(Encoding.ASCII.GetString(data.Slice(currentOffset, len)));
            currentOffset += len;

            if (!jumped)
            {
                endOffset = currentOffset;
            }
        }

        offset = endOffset;
        name = sb.ToString();
        return true;
    }

    private static ushort ReadUInt16BigEndian(ReadOnlySpan<byte> data, int offset)
        => (ushort)((data[offset] << 8) | data[offset + 1]);

    private static void WriteUInt16BigEndian(Stream stream, ushort value)
    {
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)(value & 0xFF));
    }

    private static void WriteUInt32BigEndian(Stream stream, uint value)
    {
        stream.WriteByte((byte)((value >> 24) & 0xFF));
        stream.WriteByte((byte)((value >> 16) & 0xFF));
        stream.WriteByte((byte)((value >> 8) & 0xFF));
        stream.WriteByte((byte)(value & 0xFF));
    }
}
