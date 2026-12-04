using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using HshDetectionService;

sealed class RecordingProxy : IClientProxy
{
    public List<(string Method, object?[] Args)> Messages { get; } = [];
    public Action<string, object?[]>? OnSend { get; set; }
    public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
    {
        Messages.Add((method, args));
        OnSend?.Invoke(method, args);
        return Task.CompletedTask;
    }
}

sealed class RecordingClients(string caller) : IHubCallerClients, IHubClients
{
    private readonly Dictionary<string, RecordingProxy> _clients = [];
    public RecordingProxy For(string id)
    { if (!_clients.TryGetValue(id, out var proxy)) _clients[id] = proxy = new(); return proxy; }
    public IClientProxy Caller => For(caller);
    public IClientProxy Client(string connectionId) => For(connectionId);
    public IClientProxy All => throw new NotSupportedException();
    public IClientProxy Others => throw new NotSupportedException();
    public IClientProxy AllExcept(IReadOnlyList<string> ids) => throw new NotSupportedException();
    public IClientProxy Clients(IReadOnlyList<string> ids) => throw new NotSupportedException();
    public IClientProxy Group(string name) => throw new NotSupportedException();
    public IClientProxy GroupExcept(string name, IReadOnlyList<string> ids) => throw new NotSupportedException();
    public IClientProxy Groups(IReadOnlyList<string> names) => throw new NotSupportedException();
    public IClientProxy OthersInGroup(string name) => throw new NotSupportedException();
    public IClientProxy User(string id) => throw new NotSupportedException();
    public IClientProxy Users(IReadOnlyList<string> ids) => throw new NotSupportedException();
}

sealed class RecordingContext(string id) : HubCallerContext
{
    public override string ConnectionId => id;
    public override string? UserIdentifier => null;
    public override ClaimsPrincipal? User => null;
    public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
    public override IFeatureCollection Features { get; } = new FeatureCollection();
    public override CancellationToken ConnectionAborted => CancellationToken.None;
    public override void Abort() { }
}

sealed class RecordingGroups : IGroupManager
{
    public Task AddToGroupAsync(string id, string group, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task RemoveFromGroupAsync(string id, string group, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

sealed class RecordingHubContext(RecordingClients clients) : IHubContext<DetectionHub>
{
    public IHubClients Clients => clients;
    public IGroupManager Groups { get; } = new RecordingGroups();
}
