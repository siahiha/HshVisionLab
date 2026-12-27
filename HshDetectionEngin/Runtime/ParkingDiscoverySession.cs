namespace HshDetectionEngin;

// Store only unique, successfully examined frames. Slow inference is not a camera
// failure, and a missed scheduling slot is not evidence that a place is empty.
internal sealed class ParkingDiscoverySession(ParkingSpot[] original, ParkingDiscoveryOptions options)
{
    private readonly List<IReadOnlyList<ParkingBox>> _frames = [];
    private readonly HashSet<(long, long, DateTime?)> _seen = [];
    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
    private readonly HashSet<string> _originalIds = original.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
    private ParkingSample? _latest;
    public int Samples => _frames.Count;

    public bool Add(ParkingSample? sample, long session, long sequence, bool freshAtCapture)
    {
        if (!freshAtCapture || sample is not { Status: "ok", CapturedAtUtc: { } captured } || Samples == 30)
            return false;
        var identity = session != 0 ? (session, sequence, (DateTime?)null) : (0L, 0L, (DateTime?)captured);
        if (!_seen.Add(identity)) return false;
        if (sample.Boxes.Count > ParkingSpotDiscovery.MaximumBoxes)
            throw new ParkingSettingsException("discovery_capacity");
        _frames.Add(sample.Boxes.ToArray());
        _latest = sample;
        return true;
    }

    public ParkingDiscoveryResult? Preview(CancellationToken token)
    {
        if (Samples < 3) return null;
        var result = ParkingSpotDiscovery.Analyze(original, _frames, options, token);
        string Id(string key)
        {
            if (!_ids.TryGetValue(key, out string? id)) _ids.Add(key, id = Guid.NewGuid().ToString("N"));
            return id;
        }
        var spots = result.Spots.Select(s =>
        {
            string id = _originalIds.Contains(s.Id) ? s.Id : Id("spot:" + s.Name);
            var oldSupportIds = original.FirstOrDefault(o => o.Id == s.Id)?.SupportPoints?.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            return s with
            {
                Id = id,
                SupportPoints = s.SupportPoints?.Select((p, i) => p with
                {
                    Id = oldSupportIds?.Contains(p.Id) == true ? p.Id : Id("support:" + id + ":" + i)
                }).ToArray()
            };
        }).ToArray();
        return result with { Spots = spots, Samples = Samples, Sample = _latest };
    }

    public ParkingDiscoveryResult Complete(CancellationToken token) => Preview(token) ?? throw new ParkingSettingsException("parking_insufficient_samples");

    public ParkingDiscoveryResult? Progress(CancellationToken token) => Preview(token) ??
        (_latest is null ? null : new(original, 0, 0, 0, Samples, _latest));
}
