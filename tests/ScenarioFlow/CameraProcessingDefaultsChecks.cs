using HshDetectionEngin;

internal static class CameraProcessingDefaultsChecks
{
    public static void Run(Action<bool, string> check)
    {
        CheckRoiDefaults(check);
        CheckLegacyProcessing(check);
        CheckLegacyPolygon(check);
    }

    private static void CheckRoiDefaults(Action<bool, string> check)
    {
        var camera = new CameraSettings
        {
            CameraCode = "  west  ",
            ProcessingSchemaVersion = 2,
            PlateEnabled = true,
            FaceEnabled = true,
            Rois =
            [
                new() { Id = "stable", Name = " Gate ", ProcessingMode = "parallel" },
                new() { Id = "", Name = "gate", ProcessingMode = "invalid" },
                new() { Name = " " }
            ]
        };
        camera.TrackingCompletion.SampleTypes = [new() { Kind = AnalysisKind.Face, Capacity = 7 }];
        camera.EnsureProcessingDefaults();

        check(camera.CameraCode == "west" && camera.ProcessingSchemaVersion == CameraSettings.ProcessingSchemaVersionCurrent,
            "Legacy settings should be upgraded and the camera code trimmed");
        check(camera.TrackingCompletion.SampleTypes.Select(s => (s.Kind, s.Capacity))
                .SequenceEqual([(AnalysisKind.Face, 7), (AnalysisKind.Plate, 64)]),
            "Only missing sample types should receive a default capacity");
        check(camera.Rois.Select(r => r.Name).SequenceEqual(["Gate", "gate (2)", "ROI 3"]),
            "ROI names should be unique without changing their case");
        check(camera.Rois[0].Id == "stable" && Guid.TryParseExact(camera.Rois[1].Id, "N", out _),
            "Only missing ROI identifiers should be generated");
        check(camera.Rois[0].ProcessingMode == RoiProcessingModes.Parallel &&
              camera.Rois[1].ProcessingMode == RoiProcessingModes.Sequential,
            "ROI processing modes should normalize or fall back to sequential");
        var items = camera.Rois.SelectMany(r => r.Processing).ToArray();
        check(camera.Rois.All(r => r.Processing.Select(p => p.Kind).SequenceEqual([ProcessingType.Plate, ProcessingType.Face])),
            "Old empty ROIs should receive plate and face processing in order");
        check(items.Select(p => p.Id).Distinct().Count() == 6, "Each legacy default should be cloned independently");

        camera.EnsureProcessingDefaults();
        check(camera.Rois.SelectMany(r => r.Processing).SequenceEqual(items),
            "Reapplying current settings should keep processing objects and order");
    }

    private static void CheckLegacyProcessing(Action<bool, string> check)
    {
        var legacy = new CameraProcessingSettings { Type = "face", Name = " Front ", MaxFps = 90, Threads = 12 };
        var camera = new CameraSettings
        {
            RoiLeft = -1,
            RoiTop = 0.2,
            RoiRight = 0.8,
            RoiBottom = 2,
            RoiEnabled = false,
            Processing = [legacy]
        };
        camera.EnsureProcessingDefaults();

        var roi = camera.Rois.Single();
        check(!roi.Enabled && roi.Points.Select(p => (p.X, p.Y)).SequenceEqual([(0d, 0.2), (0.8, 0.2), (0.8, 1d), (0d, 1d)]),
            "A legacy processing list without a polygon should reuse the bounded camera rectangle");
        var migrated = roi.Processing.Single();
        check(camera.Processing.Count == 0 && migrated.Id != legacy.Id && !ReferenceEquals(migrated.Options, legacy.Options),
            "Processing should move to a separate ROI copy before clearing the old list");
        check(migrated.Kind == ProcessingType.Face && migrated.Name == "Front" && migrated.MaxFps == 60 && migrated.Threads == 8,
            "Processing settings should be normalized before migration");
        check(camera.FaceEnabled && !camera.PlateEnabled, "Camera flags should reflect enabled processing items");
    }

    private static void CheckLegacyPolygon(Action<bool, string> check)
    {
        var camera = new CameraSettings { RoiPolygon = [new(-1, 0), new(1, 0), new(1, 2)] };
        camera.EnsureProcessingDefaults();

        var roi = camera.Rois.Single();
        check(roi.Points.Select(p => (p.X, p.Y)).SequenceEqual([(0d, 0d), (1d, 0d), (1d, 1d)]),
            "A legacy polygon should retain its point order and stay within the frame");
        check(roi.Processing.Count == 0 && !camera.PlateEnabled && !camera.FaceEnabled,
            "Current schema should not create processing for an empty ROI");
    }
}
