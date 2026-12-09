using HshDetectionEngin;

namespace HshDetectionService;

public sealed class ParkingMonitor : BackgroundService
{
    private readonly ParkingSampler _sampler;

    public ParkingMonitor(ParkingStore store, DetectionRuntimeHost host, ParkingHistoryStore history)
    {
        _sampler = new ParkingSampler(() => store.Cameras,
            id => host.TryGetCamera(id, out Camera? camera) ? camera : null,
            () => host.IsReady && host.License.IsValid, recordHistory: history.Apply, readCheckpoints: history.ReadCheckpoints,
            findRunningCamera: (source, transport) => host.FindRunningCamera(source, transport));
    }

    public ParkingSample GetSample(ParkingCamera camera) => _sampler.GetSample(camera);
    public IAsyncEnumerable<ParkingLiveFrame> WatchLiveAsync(ParkingCamera camera, CancellationToken token) =>
        _sampler.WatchLiveAsync(camera, token);
    public Task<ParkingSample?> PreviewAsync(ParkingCamera camera, CancellationToken token) =>
        _sampler.PreviewAsync(camera, token);
    public Task<byte[]?> TestSourceAsync(ParkingCamera camera, CancellationToken token) =>
        _sampler.TestSourceAsync(camera, token);
    internal Task<byte[]?>? TryTestActiveSourceAsync(string source, string transport, CancellationToken token) =>
        _sampler.TryTestActiveSourceAsync(source, transport, token);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => _sampler.RunAsync(stoppingToken);

    public override void Dispose()
    {
        _sampler.Dispose();
        base.Dispose();
    }
}
