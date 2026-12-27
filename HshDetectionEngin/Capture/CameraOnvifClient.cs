using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace HshDetectionEngin.Capture;

public sealed record OnvifCameraDevice(string Id, string Name, string Host);

public sealed record OnvifCameraProfile(string Name, string SourceUrl)
{
    public override string ToString() => Name;
}

public sealed class OnvifCameraException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public sealed class CameraOnvifClient
{
    private static readonly XNamespace Discovery = "http://schemas.xmlsoap.org/ws/2005/04/discovery";
    private static readonly XNamespace Addressing = "http://schemas.xmlsoap.org/ws/2004/08/addressing";
    private static readonly IPEndPoint Multicast = new(IPAddress.Parse("239.255.255.250"), 3702);
    private const int DeviceLimit = 128;

    internal sealed record Endpoint(Uri Uri, string Name, IPAddress Address);

    private sealed record CachedDevice(Endpoint Endpoint, DateTime ExpiresUtc);

    private readonly Dictionary<string, CachedDevice> _cache = new();
    private readonly SemaphoreSlim _discovery = new(1, 1);
    private readonly SemaphoreSlim _connections = new(3, 3);

    public async Task<IReadOnlyList<OnvifCameraDevice>> DiscoverAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_discovery.Wait(0)) throw new OnvifCameraException("onvif_busy");
        try
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up && nic.SupportsMulticast &&
                    nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Where(ip => ip.Address.AddressFamily == AddressFamily.InterNetwork && ip.PrefixLength > 0)
                .DistinctBy(ip => ip.Address).Take(32).ToArray();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var replies = await Task.WhenAll(addresses.Select(ip => ProbeAsync(ip, timeout.Token))).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var devices = new List<OnvifCameraDevice>();
            lock (_cache)
            {
                var now = DateTime.UtcNow;
                foreach (string key in _cache.Where(pair => pair.Value.ExpiresUtc <= now).Select(pair => pair.Key).ToList())
                    _cache.Remove(key);
                foreach (Endpoint endpoint in replies.SelectMany(group => group)
                             .DistinctBy(entry => entry.Uri).Take(DeviceLimit))
                {
                    string? id = _cache.FirstOrDefault(pair => pair.Value.Endpoint.Uri == endpoint.Uri).Key;
                    if (id == null)
                    {
                        if (_cache.Count >= DeviceLimit * 2)
                            _cache.Remove(_cache.MinBy(pair => pair.Value.ExpiresUtc).Key);
                        id = Guid.NewGuid().ToString("N");
                    }
                    _cache[id] = new CachedDevice(endpoint, now.AddMinutes(10));
                    devices.Add(new(id, endpoint.Name, endpoint.Address.ToString()));
                }
            }
            return devices.OrderBy(device => device.Name).ThenBy(device => device.Host).ToArray();
        }
        catch (NetworkInformationException) { throw new OnvifCameraException("onvif_unavailable"); }
        finally { _discovery.Release(); }
    }

    public async Task<IReadOnlyList<OnvifCameraProfile>> GetProfilesAsync(string deviceId, string? username,
        string? password, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Endpoint endpoint;
        lock (_cache)
        {
            if (string.IsNullOrEmpty(deviceId) || !_cache.TryGetValue(deviceId, out var cached) ||
                cached.ExpiresUtc <= DateTime.UtcNow)
                throw new OnvifCameraException("onvif_device_expired");
            endpoint = cached.Endpoint;
        }
        if ((username?.Length ?? 0) > 1024 || (password?.Length ?? 0) > 1024)
            throw new OnvifCameraException("onvif_auth");
        if (!_connections.Wait(0)) throw new OnvifCameraException("onvif_busy");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var session = new CameraOnvifSession(endpoint.Uri, endpoint.Address, username, password);
            return await session.GetProfilesAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new OnvifCameraException("onvif_timeout"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or XmlException or ArgumentException or UriFormatException)
        { throw new OnvifCameraException("onvif_unavailable"); }
        finally { _connections.Release(); }
    }

    private static async Task<List<Endpoint>> ProbeAsync(UnicastIPAddressInformation local, CancellationToken token)
    {
        var matches = new List<Endpoint>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local.Address, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.Address.GetAddressBytes());
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
            string messageId = $"urn:uuid:{Guid.NewGuid()}";
            XNamespace soap = CameraOnvifSession.Soap;
            var probe = new XElement(soap + "Envelope",
                new XAttribute(XNamespace.Xmlns + "d", Discovery),
                new XAttribute(XNamespace.Xmlns + "a", Addressing),
                new XAttribute(XNamespace.Xmlns + "dn", "http://www.onvif.org/ver10/network/wsdl"),
                new XElement(soap + "Header", new XElement(Addressing + "MessageID", messageId),
                    new XElement(Addressing + "To", "urn:schemas-xmlsoap-org:ws:2005:04:discovery"),
                    new XElement(Addressing + "Action", Discovery.NamespaceName + "/Probe")),
                new XElement(soap + "Body", new XElement(Discovery + "Probe",
                    new XElement(Discovery + "Types", "dn:NetworkVideoTransmitter"))));
            byte[] datagram = Encoding.UTF8.GetBytes(probe.ToString());
            await udp.SendAsync(datagram, Multicast, token).ConfigureAwait(false);
            // Repeat the same message ID so a lost UDP request does not hide a device.
            await Task.Delay(Random.Shared.Next(100, 251), token).ConfigureAwait(false);
            await udp.SendAsync(datagram, Multicast, token).ConfigureAwait(false);
            uint mask = BitConverter.ToUInt32(local.IPv4Mask.GetAddressBytes());
            uint localSubnet = BitConverter.ToUInt32(local.Address.GetAddressBytes()) & mask;
            for (int i = 0; i < 256 && matches.Count < DeviceLimit; i++)
            {
                UdpReceiveResult packet = await udp.ReceiveAsync(token).ConfigureAwait(false);
                IPAddress peer = packet.RemoteEndPoint.Address;
                if ((BitConverter.ToUInt32(peer.GetAddressBytes()) & mask) != localSubnet
                    || IPAddress.IsLoopback(peer) || peer.Equals(IPAddress.Any)) continue;
                ReadMatches(packet.Buffer, peer, messageId, matches);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException) { /* A disconnected or multicast-disabled interface must not hide other replies. */ }
        return matches;
    }

    internal static void ReadMatches(byte[] datagram, IPAddress peer, string messageId, List<Endpoint> matches)
    {
        try
        {
            using var bytes = new MemoryStream(datagram);
            var envelope = CameraOnvifSession.ReadXml(bytes).Root;
            XNamespace soap = CameraOnvifSession.Soap;
            if ((string?)envelope?.Element(soap + "Header")?.Element(Addressing + "RelatesTo") != messageId)
                return;
            var reply = envelope.Element(soap + "Body")?.Element(Discovery + "ProbeMatches");
            if (reply == null) return;
            foreach (var match in reply.Elements(Discovery + "ProbeMatch").Take(DeviceLimit - matches.Count))
            {
                var urls = ((string?)match.Element(Discovery + "XAddrs") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var endpoint = urls.Select(url => CameraOnvifSession.PeerUri(url, peer, false))
                    .OfType<Uri>().OrderByDescending(uri => uri.Scheme == "https").FirstOrDefault();
                if (endpoint == null || matches.Any(entry => entry.Uri == endpoint)) continue;
                var scopes = ((string?)match.Element(Discovery + "Scopes") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                const string namePrefix = "onvif://www.onvif.org/name/";
                string? nameScope = scopes.FirstOrDefault(s => s.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase));
                string name = nameScope == null ? "" : Uri.UnescapeDataString(nameScope[namePrefix.Length..]);
                matches.Add(new(endpoint, SafeName(name, peer.ToString()), peer));
            }
        }
        catch (XmlException) { /* Ignore malformed discovery datagrams. */ }
        catch (UriFormatException) { /* A device may advertise an unusable address. */ }
    }

    internal static string SafeName(string? value, string fallback)
    {
        string name = string.Concat((value ?? "").Where(c => !char.IsControl(c)).Take(128)).Trim();
        return name.Length == 0 ? fallback : name;
    }
}
