namespace HshVisionLab;

public sealed partial class MainForm
{
    private ParkingStore? _parkingStore;
    private ParkingHistoryStore? _parkingHistory;
    private ParkingSampler? _parkingSampler;
    private ParkingForm? _parkingForm;
    private CancellationTokenSource? _parkingCancellation;
    private Task? _parkingLoop;
    // The main display maintains UI order. Only publish a new lookup when membership changes.
    private volatile Dictionary<string, CameraRuntime> _parkingShared = new();

    private void RefreshParkingSharedCameras() => _parkingShared = new(_cameras);

    private void StartParking()
    {
        if (_parkingSampler is not null) return;
        var store = new ParkingStore(Path.Combine(AppContext.BaseDirectory, "parking.json"),
            id => _parkingShared.ContainsKey(id),
            name => VehicleModelCatalog.Enumerate().Any(m => m.Capability == "VehicleDetection" && m.Name == name),
            (model, size) => VehicleModelCatalog.InputSizes(model).Contains(size));
        var history = new ParkingHistoryStore(Path.Combine(AppContext.BaseDirectory, "database", "events.db"),
            Path.Combine(AppContext.BaseDirectory, "media", "parking"));
        var sampler = new ParkingSampler(() => store.Cameras, id => _parkingShared.GetValueOrDefault(id),
            () => _license.IsValid, recordHistory: history.Apply, readCheckpoints: history.ReadCheckpoints,
            findRunningCamera: (source, transport) => _parkingShared.Values.FirstOrDefault(c => c.IsRunning &&
                HshDetectionEngin.Capture.CameraSourceSetup.MatchesRunningSource(c.FrameSource, c.Settings.Transport, source, transport)));
        _parkingStore = store;
        _parkingHistory = history;
        _parkingSampler = sampler;
        _parkingCancellation = new();
        _parkingLoop = sampler.RunAsync(_parkingCancellation.Token);
    }

    private void OpenParkingControl()
    {
        if (_parkingForm is { IsDisposed: false } open)
        {
            if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
            if (!open.Visible) open.Show(this);
            open.Activate();
            return;
        }
        try { StartParking(); }
        catch (Exception)
        {
            PushStatus(UiLocalization.IsPersian ? "تنظیمات جای پارک قابل خواندن نیست." : "Unable to read parking settings.", true);
            return;
        }
        _parkingForm = new ParkingForm(_parkingStore!, _parkingSampler!, _parkingHistory!, () => _cameras.Values.ToArray());
        _parkingForm.FormClosed += (_, _) => _parkingForm = null;
        _parkingForm.Show(this);
    }

    private void StopParking()
    {
        _parkingForm?.Close();
        _parkingCancellation?.Cancel();
        _parkingSampler?.Dispose();
        _parkingLoop?.GetAwaiter().GetResult();
        _parkingCancellation?.Dispose();
    }
}
