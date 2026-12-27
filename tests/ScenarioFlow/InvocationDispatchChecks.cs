using HshDetectionService;
using Microsoft.Extensions.Logging.Abstractions;

internal static class InvocationDispatchChecks
{
    public static async Task Run(Action<bool, string> check, string root, DetectionEventEnvelope scenario)
    {
        var paths = new ServicePaths(root);
        var settings = new ServiceSettingsStore(paths);
        var config = settings.Service;
        config.Invocations =
        [
            new()
            {
                Id = "db", Type = "Sql",
                Sql = new() { ConnectionString = "Data Source=:memory:", CommandText = "CREATE TABLE Sample (Id INTEGER)" }
            },
            new() { Id = "web", Web = new() { Url = "https://example.invalid/", Method = "POST" } }
        ];
        settings.SaveService(config);
        using var store = new EventStore(paths);
        using var delivery = new InvocationDeliveryService(store, settings, new ArtifactStore(paths),
            new FailingClientFactory(), NullLogger<InvocationDeliveryService>.Instance);

        var sql = await delivery.TestLatestAsync("db", scenario, CancellationToken.None);
        check(sql is { Success: true, Method: "SQL", Error: null } && sql.Target == config.Invocations[0].Sql.CommandText,
            "SQL dispatch should execute the configured command and retain its target");
        var web = await delivery.TestLatestAsync("web", scenario, CancellationToken.None);
        check(web is { Success: false, Method: "POST", Error: "Synthetic failure", ResponseStatusCode: null, RequestPayload: null },
            "Web dispatch should report exceptions without a response or request payload");
    }

    private sealed class FailingClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Synthetic failure");
    }
}
