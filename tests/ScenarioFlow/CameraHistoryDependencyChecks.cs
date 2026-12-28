using System.Drawing;
using HshDetectionEngin;
using HshDetectionEngin.Licensing;

internal static class CameraHistoryDependencyChecks
{
    public static void Run(Action<bool, string> check)
    {
        var observed = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        using var plateCrop = new Bitmap(2, 1);
        using var faceCrop = new Bitmap(1, 2);
        var plate = new CameraRuntime.HistoryItem(plateCrop, "TEST", .9f, observed, "owner");
        var face = new AnalysisDetection(AnalysisKind.Face, "Sample", .8f, new Rectangle(0, 0, 1, 2));
        var analysis = new CameraRuntime.AnalysisHistoryItem(faceCrop, face, observed);
        var archive = new ArchiveProbe(plate, analysis);
        var settings = new CameraSettings { Id = "synthetic-" + Guid.NewGuid().ToString("N"), Enabled = false };
        var source = new ParkingUsbFrameChecks.TestCameraSource();
        using (var camera = new CameraRuntime(settings, source, processingRegistry: null,
            license: LicenseValidator.Load(string.Empty), enableTrackingCompletion: false, historyArchive: archive))
        {
            check(ReferenceEquals(camera.ArchivedHistory.Single(), plate) && archive.PlateCamera == settings.Id,
                "Archived plates should come from the supplied archive for this camera");
            check(ReferenceEquals(camera.ArchivedAnalysisHistory.Single(), analysis) &&
                  archive.AnalysisCamera == settings.Id && archive.AnalysisKindFilter is null,
                "Archived analysis should request all kinds for this camera");

            var until = observed.AddMinutes(2);
            camera.ClearDetectionHistory(observed.ToLocalTime(), until.ToLocalTime());
            check(archive.RemovedCamera == settings.Id &&
                  archive.FromUtc is { Kind: DateTimeKind.Utc } && archive.FromUtc == observed &&
                  archive.ToUtc is { Kind: DateTimeKind.Utc } && archive.ToUtc == until,
                "History removal should pass the camera and both UTC boundaries to the supplied archive");
        }
        check(source.Starts == 0 && plateCrop.Width == 2 && faceCrop.Height == 2,
            "Archive access should leave capture stopped and loaded images owned by the caller");
    }

    private sealed class ArchiveProbe(CameraRuntime.HistoryItem plate, CameraRuntime.AnalysisHistoryItem analysis)
        : ICameraHistoryArchive
    {
        public string? PlateCamera { get; private set; }
        public string? AnalysisCamera { get; private set; }
        public AnalysisKind? AnalysisKindFilter { get; private set; }
        public string? RemovedCamera { get; private set; }
        public DateTime? FromUtc { get; private set; }
        public DateTime? ToUtc { get; private set; }

        public IReadOnlyList<CameraRuntime.HistoryItem> LoadPlate(string cameraId)
        {
            PlateCamera = cameraId;
            return [plate];
        }

        public IReadOnlyList<CameraRuntime.AnalysisHistoryItem> LoadAnalysis(string cameraId, AnalysisKind? kind = null)
        {
            AnalysisCamera = cameraId;
            AnalysisKindFilter = kind;
            return [analysis];
        }

        public void Remove(string cameraId, DateTime? fromUtc, DateTime? toUtc)
        {
            RemovedCamera = cameraId;
            FromUtc = fromUtc;
            ToUtc = toUtc;
        }

        public bool TryAppendPlate(string cameraId, CameraRuntime.HistoryItem item) =>
            throw new InvalidOperationException("Reading or clearing history must not append a plate");

        public bool TryAppendAnalysis(string cameraId, CameraRuntime.AnalysisHistoryItem item) =>
            throw new InvalidOperationException("Reading or clearing history must not append an analysis");
    }
}
