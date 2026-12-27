using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace HshDetectionEngin.Capture;

internal sealed class CameraOnvifSession : IDisposable
{
    internal static readonly XNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace Device = "http://www.onvif.org/ver10/device/wsdl";
    private static readonly XNamespace Media = "http://www.onvif.org/ver10/media/wsdl";
    private static readonly XNamespace Media2 = "http://www.onvif.org/ver20/media/wsdl";
    private static readonly XNamespace Schema = "http://www.onvif.org/ver10/schema";
    private const int MaxSoapBytes = 2 * 1024 * 1024;
    private readonly Uri _device;
    private readonly IPAddress _peer;
    private readonly string? _username;
    private readonly string _password;
    private readonly HttpClient _http;

    internal CameraOnvifSession(Uri device, IPAddress peer, string? username, string? password)
    {
        _device = device;
        _peer = peer;
        _username = username;
        _password = password ?? "";
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            MaxResponseHeadersLength = 32
        };
        if (!string.IsNullOrEmpty(username))
            handler.Credentials = new PeerCredentials(peer, new NetworkCredential(username, password));
        _http = new HttpClient(handler) { MaxResponseContentBufferSize = MaxSoapBytes };
    }

    private sealed class PeerCredentials(IPAddress peer, NetworkCredential credentials) : ICredentials
    {
        public NetworkCredential? GetCredential(Uri uri, string authType)
            => IPAddress.TryParse(uri.Host, out var host) && host.Equals(peer) &&
               (authType.Equals("Digest", StringComparison.OrdinalIgnoreCase) ||
                (uri.Scheme == "https" && authType.Equals("Basic", StringComparison.OrdinalIgnoreCase)))
                ? credentials : null;
    }

    internal async Task<IReadOnlyList<OnvifCameraProfile>> GetProfilesAsync(CancellationToken token)
    {
        var services = new List<(XNamespace Namespace, Uri Endpoint)>();
        try
        {
            var serviceList = await CallAsync(_device, new XElement(Device + "GetServices",
                new XElement(Device + "IncludeCapability", false)), token).ConfigureAwait(false);
            foreach (var service in serviceList.Elements(Device + "Service"))
            {
                string? ns = (string?)service.Element(Device + "Namespace");
                var endpoint = PeerUri((string?)service.Element(Device + "XAddr"), _peer, false);
                if ((ns == Media.NamespaceName || ns == Media2.NamespaceName) && endpoint != null &&
                    !services.Any(s => s.Namespace.NamespaceName == ns))
                    services.Add((XNamespace.Get(ns), endpoint));
            }
        }
        catch (OnvifCameraException ex) when (ex.Code == "onvif_unavailable") { /* Older devices expose GetCapabilities. */ }
        if (services.Count == 0)
        {
            var capabilities = await CallAsync(_device, new XElement(Device + "GetCapabilities",
                new XElement(Device + "Category", "Media")), token).ConfigureAwait(false);
            var endpoint = PeerUri((string?)capabilities.Descendants(Schema + "Media").FirstOrDefault()?.Element(Schema + "XAddr"),
                _peer, false);
            if (endpoint != null) services.Add((Media, endpoint));
        }
        foreach (var (ns, endpoint) in services.OrderByDescending(s => s.Namespace == Media2))
        {
            try
            {
                var profiles = await ReadProfilesAsync(ns, endpoint, token).ConfigureAwait(false);
                if (profiles.Count > 0) return profiles;
            }
            catch (OnvifCameraException ex) when (ex.Code == "onvif_unavailable") { }
        }
        throw new OnvifCameraException("onvif_unavailable");
    }

    private async Task<List<OnvifCameraProfile>> ReadProfilesAsync(XNamespace ns, Uri endpoint, CancellationToken token)
    {
        var list = await CallAsync(endpoint, new XElement(ns + "GetProfiles"), token).ConfigureAwait(false);
        var profiles = new List<OnvifCameraProfile>();
        foreach (var profile in list.Elements(ns + "Profiles").Take(32))
        {
            string? profileToken = (string?)profile.Attribute("token");
            if (string.IsNullOrWhiteSpace(profileToken)) continue;
            var setup = ns == Media2 ? new XElement(ns + "Protocol", "RTSP") :
                new XElement(ns + "StreamSetup", new XElement(Schema + "Stream", "RTP-Unicast"),
                    new XElement(Schema + "Transport", new XElement(Schema + "Protocol", "RTSP")));
            try
            {
                var response = await CallAsync(endpoint, new XElement(ns + "GetStreamUri", setup,
                    new XElement(ns + "ProfileToken", profileToken)), token).ConfigureAwait(false);
                Uri? uri = PeerUri((string?)response.Descendants().FirstOrDefault(e => e.Name.LocalName == "Uri"),
                    _peer, true);
                if (uri == null) continue;
                var stream = new UriBuilder(uri);
                if (!string.IsNullOrEmpty(_username))
                {
                    stream.UserName = Uri.EscapeDataString(_username);
                    stream.Password = Uri.EscapeDataString(_password);
                }
                string? name = (string?)profile.Elements().FirstOrDefault(e => e.Name.LocalName == "Name");
                profiles.Add(new(CameraOnvifClient.SafeName(name, CameraOnvifClient.SafeName(profileToken, "ONVIF")),
                    stream.Uri.AbsoluteUri));
            }
            catch (OnvifCameraException ex) when (ex.Code == "onvif_unavailable") { /* Profiles may omit video. */ }
        }
        return profiles;
    }

    // Keep requests on the replying interface's device even when firmware publishes a hostname or wildcard.
    // Redirects and HTTP proxies are disabled on the transport.
    internal static Uri? PeerUri(string? address, IPAddress peer, bool stream)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
            (stream ? uri.Scheme is not ("rtsp" or "rtsps") : uri.Scheme is not ("http" or "https")) ||
            (!stream && uri.UserInfo.Length != 0)) return null;
        if (IPAddress.TryParse(uri.Host, out var ip) && !(ip.Equals(peer) || ip.Equals(IPAddress.Any)))
            return null;
        return new UriBuilder(uri) { Host = peer.ToString(), Fragment = "" }.Uri;
    }

    private async Task<XElement> CallAsync(Uri endpoint, XElement operation, CancellationToken token)
    {
        var header = new XElement(Soap + "Header");
        if (!string.IsNullOrEmpty(_username)) header.Add(SecurityHeader(_username, _password));
        var message = new XElement(Soap + "Envelope", new XAttribute(XNamespace.Xmlns + "s", Soap),
            header, new XElement(Soap + "Body", operation));
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Content = new StringContent(message.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "application/soap+xml");
        request.Content.Headers.ContentType!.Parameters.Add(new NameValueHeaderValue("action",
            $"\"{operation.Name.NamespaceName}/{operation.Name.LocalName}\""));
        using HttpResponseMessage response = await _http.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new OnvifCameraException("onvif_auth");
        using Stream bytes = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        XElement? payload;
        try { payload = ReadXml(bytes).Root?.Element(Soap + "Body")?.Elements().FirstOrDefault(); }
        catch (XmlException) { throw new OnvifCameraException("onvif_unavailable"); }
        if (payload?.Name == Soap + "Fault" && payload.Descendants(Soap + "Value").Any(v =>
            v.Value.EndsWith("NotAuthorized", StringComparison.Ordinal) || v.Value.EndsWith("FailedAuthentication", StringComparison.Ordinal)))
            throw new OnvifCameraException("onvif_auth");
        if (!response.IsSuccessStatusCode || payload?.Name != operation.Name.Namespace + (operation.Name.LocalName + "Response"))
            throw new OnvifCameraException("onvif_unavailable");
        return payload;
    }

    // ONVIF UsernameToken password digest uses SHA-1 over the raw nonce, UTC timestamp and password.
    private static XElement SecurityHeader(string username, string password)
    {
        const string oasis = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-";
        XNamespace security = oasis + "wssecurity-secext-1.0.xsd";
        XNamespace utility = oasis + "wssecurity-utility-1.0.xsd";
        byte[] nonce = RandomNumberGenerator.GetBytes(20);
        string created = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        digest.AppendData(nonce);
        digest.AppendData(Encoding.UTF8.GetBytes(created));
        digest.AppendData(Encoding.UTF8.GetBytes(password));
        return new XElement(security + "Security", new XAttribute(Soap + "mustUnderstand", "1"),
            new XElement(security + "UsernameToken",
                new XElement(security + "Username", username),
                new XElement(security + "Password", new XAttribute("Type", oasis + "username-token-profile-1.0#PasswordDigest"),
                    Convert.ToBase64String(digest.GetHashAndReset())),
                new XElement(security + "Nonce", new XAttribute("EncodingType", oasis + "soap-message-security-1.0#Base64Binary"),
                    Convert.ToBase64String(nonce)),
                new XElement(utility + "Created", created)));
    }

    internal static XDocument ReadXml(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxSoapBytes
        });
        return XDocument.Load(reader);
    }

    public void Dispose() => _http.Dispose();
}
