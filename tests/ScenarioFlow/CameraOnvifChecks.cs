using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using HshDetectionEngin.Capture;
using HshDetectionService;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class CameraOnvifChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        XNamespace soap = CameraOnvifSession.Soap;
        XNamespace addressing = "http://schemas.xmlsoap.org/ws/2004/08/addressing";
        XNamespace discovery = "http://schemas.xmlsoap.org/ws/2005/04/discovery";
        var matches = new List<CameraOnvifClient.Endpoint>();
        var packet = new XElement(soap + "Envelope", new XElement(soap + "Header", new XElement(addressing + "RelatesTo", "test-id")),
            new XElement(soap + "Body", new XElement(discovery + "ProbeMatches", new XElement(discovery + "ProbeMatch",
                new XElement(discovery + "Scopes", "onvif://www.onvif.org/name/East%20Gate"),
                new XElement(discovery + "XAddrs", "http://192.0.2.2/onvif")))));
        var peer = IPAddress.Parse("192.0.2.2");
        byte[] datagram = Encoding.UTF8.GetBytes(packet.ToString());
        CameraOnvifClient.ReadMatches(datagram, peer, "other-id", matches);
        CameraOnvifClient.ReadMatches(datagram, IPAddress.Parse("192.0.2.3"), "test-id", matches);
        check(matches.Count == 0, "ONVIF rejects unrelated discovery responses and cross-device addresses");
        CameraOnvifClient.ReadMatches(datagram, peer, "test-id", matches);
        CameraOnvifClient.ReadMatches(datagram, peer, "test-id", matches);
        check(matches.Count == 1 && matches[0].Name == "East Gate", "ONVIF decodes discovery names and deduplicates replies");

        XNamespace device = "http://www.onvif.org/ver10/device/wsdl";
        XNamespace schema = "http://www.onvif.org/ver10/schema";
        XNamespace media1 = "http://www.onvif.org/ver10/media/wsdl";
        XNamespace media2 = "http://www.onvif.org/ver20/media/wsdl";
        const string user = "operator@local";
        const string password = "test#?/@:%";
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        XNamespace media = media1;
        bool legacy = false;
        bool deny = false;
        string authority = "";
        app.MapCameraOnvif();
        app.MapPost("/device", Respond);
        app.MapPost("/media", Respond);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);
        authority = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        try
        {
            using var session = new CameraOnvifSession(new Uri(authority + "/device"), IPAddress.Loopback, user, password);
            foreach (var scenario in new[] { (media1, false), (media2, false), (media1, true) })
            {
                (media, legacy) = scenario;
                var profiles = await session.GetProfilesAsync(timeout.Token);
                check(profiles.Count == 1 && profiles[0].Name == "Entrance", "ONVIF reads the selected media profile");
                var uri = new Uri(profiles.Single().SourceUrl);
                check(uri.Scheme == "rtsp" && uri.Host == "127.0.0.1" &&
                    uri.UserInfo == Uri.EscapeDataString(user) + ":" + Uri.EscapeDataString(password),
                    "ONVIF keeps the stream on the selected device and encodes credentials");
            }
            deny = true;
            bool authError = false;
            try { await session.GetProfilesAsync(timeout.Token); }
            catch (OnvifCameraException ex) when (ex.Code == "onvif_auth") { authError = true; }
            check(authError, "ONVIF returns a credential-free authentication error");

            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var result = await http.PostAsJsonAsync(authority + "/api/v1/camera-setup/onvif/profiles",
                new { deviceId = "unknown" }, timeout.Token);
            check(result.StatusCode == HttpStatusCode.BadRequest && result.Headers.CacheControl?.NoStore == true,
                "ONVIF setup rejects an unknown discovery ID and disables response caching");
        }
        finally { await app.StopAsync(); }

        async Task Respond(HttpContext context)
        {
            var doc = await XDocument.LoadAsync(context.Request.Body, LoadOptions.None, context.RequestAborted);
            var operation = doc.Root!.Element(soap + "Body")!.Elements().Single();
            string Field(string name) => doc.Descendants().Single(n => n.Name.LocalName == name).Value;
            byte[] nonce = Convert.FromBase64String(Field("Nonce"));
            string digest = Convert.ToBase64String(SHA1.HashData(nonce.Concat(Encoding.UTF8.GetBytes(Field("Created") + password)).ToArray()));
            if (deny || digest != Field("Password") || Field("Username") != user)
            {
                context.Response.StatusCode = 401;
                return;
            }
            if (legacy && operation.Name.LocalName == "GetServices")
            {
                context.Response.StatusCode = 400;
                return;
            }
            XElement fields = operation.Name.LocalName switch
            {
                "GetServices" => new XElement(device + "Service", new XElement(device + "Namespace", media.NamespaceName),
                    new XElement(device + "XAddr", authority + "/media")),
                "GetCapabilities" => new XElement(device + "Capabilities", new XElement(schema + "Media",
                    new XElement(schema + "XAddr", authority + "/media"))),
                "GetProfiles" => new XElement(media + "Profiles", new XAttribute("token", "main"),
                    new XElement(media == media1 ? schema + "Name" : media + "Name", "Entrance")),
                "GetStreamUri" when operation.Descendants().Any(n => n.Name.LocalName == "Protocol" && n.Value == "RTSP") &&
                    (string?)operation.Element(media + "ProfileToken") == "main" => media == media1
                        ? new XElement(media + "MediaUri", new XElement(schema + "Uri", "rtsp://camera.invalid/main"))
                        : new XElement(media + "Uri", "rtsp://camera.invalid/main"),
                _ => throw new InvalidOperationException("Unexpected ONVIF fixture request")
            };
            var response = new XElement(operation.Name.Namespace + (operation.Name.LocalName + "Response"), fields);
            await context.Response.WriteAsync(new XElement(soap + "Envelope", new XElement(soap + "Body", response)).ToString());
        }
    }
}
