namespace HshDetectionEngin;

public sealed class RoiPoint
{
    public double X { get; set; }
    public double Y { get; set; }

    public RoiPoint() { }

    public RoiPoint(double x, double y)
    {
        X = x;
        Y = y;
    }
}

public sealed class NamedRoi
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "ROI 1";
    public bool Enabled { get; set; } = true;
    /// <summary>Execution mode for processing items owned by this ROI.</summary>
    public string ProcessingMode { get; set; } = RoiProcessingModes.Sequential;
    public List<RoiPoint> Points { get; set; } = [];
    public List<CameraProcessingSettings> Processing { get; set; } = [];
}

public static class RoiProcessingModes
{
    public const string Sequential = "Sequential";
    public const string Parallel = "Parallel";

    public static string Normalize(string? value) =>
        string.Equals(value, Parallel, StringComparison.OrdinalIgnoreCase)
            ? Parallel
            : Sequential;
}
