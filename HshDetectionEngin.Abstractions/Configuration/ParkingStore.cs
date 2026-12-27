using System.Text.Json;

namespace HshDetectionEngin;

public sealed class ParkingSettingsException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public sealed class ParkingStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Func<string, bool>? _sharedCameraExists;
    private readonly Func<string, bool>? _modelInstalled;
    private readonly Func<string, int, bool>? _inputSizeSupported;
    private IReadOnlyList<ParkingCamera> _cameras;

    public ParkingStore(string path, Func<string, bool>? sharedCameraExists = null, Func<string, bool>? modelInstalled = null,
        Func<string, int, bool>? inputSizeSupported = null)
    {
        _path = Path.GetFullPath(path);
        _sharedCameraExists = sharedCameraExists;
        _modelInstalled = modelInstalled;
        _inputSizeSupported = inputSizeSupported;
        _cameras = File.Exists(_path)
            ? Array.AsReadOnly(JsonSerializer.Deserialize<ParkingCamera[]>(File.ReadAllText(_path), Json)
                ?? throw new InvalidDataException("Invalid parking settings."))
            : Array.Empty<ParkingCamera>();
    }

    // Published snapshots are never modified in place; a worker can finish its current cycle
    // without holding the configuration lock during capture or inference.
    public IReadOnlyList<ParkingCamera> Cameras { get { lock (_gate) return _cameras; } }

    public ParkingCamera? Find(string id)
    {
        lock (_gate)
            return _cameras.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public ParkingCamera Create(ParkingCamera draft)
    {
        lock (_gate)
        {
            string id = string.IsNullOrWhiteSpace(draft.Id) ? Guid.NewGuid().ToString("N") : draft.Id;
            if (!ValidId(id)) throw new ParkingSettingsException("invalid_id");
            if (Find(id) is not null) throw new ParkingSettingsException("duplicate_camera_id");
            var camera = Normalize(draft, null, false) with { Id = id, Revision = 1 };
            Persist([.. _cameras, camera]);
            return camera;
        }
    }

    public ParkingCamera Update(string id, ParkingCamera draft)
    {
        lock (_gate)
        {
            var current = RequireCurrent(id, draft.Revision);
            var camera = Normalize(draft, current, false) with { Id = current.Id, Revision = checked(current.Revision + 1) };
            Persist(_cameras.Select(c => ReferenceEquals(c, current) ? camera : c).ToArray());
            return camera;
        }
    }

    public void Delete(string id, long revision)
    {
        lock (_gate)
        {
            var current = RequireCurrent(id, revision);
            Persist(_cameras.Where(c => !ReferenceEquals(c, current)).ToArray());
        }
    }

    public ParkingCamera PreparePreview(ParkingCamera draft)
    {
        lock (_gate)
        {
            var current = draft.Revision > 0 ? RequireCurrent(draft.Id, draft.Revision) : null;
            return Normalize(draft, current, true);
        }
    }

    public ParkingCamera PrepareSourceTest(ParkingCamera draft)
    {
        lock (_gate)
        {
            var current = draft.Revision > 0 ? RequireCurrent(draft.Id, draft.Revision) : null;
            return NormalizeSource(draft, current);
        }
    }

    private ParkingCamera RequireCurrent(string id, long revision)
    {
        var current = Find(id) ?? throw new ParkingSettingsException("camera_not_found");
        if (current.Revision != revision) throw new ParkingSettingsException("parking_conflict");
        return current;
    }

    private ParkingCamera Normalize(ParkingCamera draft, ParkingCamera? current, bool preview)
    {
        string name = draft.Name?.Trim() ?? "";
        if (!preview && string.IsNullOrEmpty(name)) throw new ParkingSettingsException("invalid_name");
        if (draft.TargetType is not (ParkingTarget.Vehicle or ParkingTarget.Person))
            throw new ParkingSettingsException("invalid_target_type");
        if (draft.IntervalSeconds is < 1 or > 3600)
            throw new ParkingSettingsException("invalid_interval");
        if (draft.OccupiedConfirmations < 1)
            throw new ParkingSettingsException("invalid_occupied_confirmations");
        if (draft.EmptyConfirmations < 1)
            throw new ParkingSettingsException("invalid_empty_confirmations");
        if (draft.AmbiguityTimeoutSeconds is < 0 or > 3600)
            throw new ParkingSettingsException("invalid_ambiguity_timeout");
        if (!float.IsFinite(draft.Confidence) || draft.Confidence is < .01f or > 1)
            throw new ParkingSettingsException("invalid_confidence");
        var spots = draft.Spots ?? [];
        bool noModel = string.IsNullOrWhiteSpace(draft.Model);
        if (noModel ? preview || spots.Length > 0 : _modelInstalled?.Invoke(draft.Model) == false)
            throw new ParkingSettingsException("model_unavailable");
        if (draft.InputSize is not (0 or 416 or 640 or 960) ||
            !noModel && draft.InputSize != 0 && _inputSizeSupported?.Invoke(draft.Model, draft.InputSize) == false)
            throw new ParkingSettingsException("invalid_input_size");

        var normalizedSource = NormalizeSource(draft, current);
        var normalizedSpots = new List<ParkingSpot>(spots.Length);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spot in spots)
        {
            if (spot is null || !ValidId(spot.Id) || !double.IsFinite(spot.X) || spot.X is < 0 or > 1 ||
                !double.IsFinite(spot.Y) || spot.Y is < 0 or > 1 || string.IsNullOrWhiteSpace(spot.Name))
                throw new ParkingSettingsException("invalid_spot");
            string spotName = spot.Name.Trim();
            if (!ids.Add(spot.Id) || !names.Add(spotName))
                throw new ParkingSettingsException("duplicate_spot");
            var support = spot.SupportPoints ?? current?.Spots.FirstOrDefault(s => s.Id == spot.Id)?.SupportPoints;
            if (support is not null)
            {
                if (support.Length > ParkingSpot.MaximumSupportPoints)
                    throw new ParkingSettingsException("invalid_support_points");
                var pointIds = new HashSet<string>(StringComparer.Ordinal);
                var positions = new HashSet<(double, double)> { (spot.X, spot.Y) };
                foreach (var point in support)
                    if (point is null || !ValidId(point.Id) || !pointIds.Add(point.Id) ||
                        !double.IsFinite(point.X) || point.X is < 0 or > 1 ||
                        !double.IsFinite(point.Y) || point.Y is < 0 or > 1 || !positions.Add((point.X, point.Y)))
                        throw new ParkingSettingsException("invalid_support_points");
            }
            normalizedSpots.Add(spot with { Name = spotName, SupportPoints = support?.ToArray() });
        }
        return normalizedSource with
        {
            Name = name,
            CameraCode = draft.CameraCode?.Trim() ?? "",
            Model = noModel ? "" : draft.Model,
            Spots = normalizedSpots.ToArray()
        };
    }

    private ParkingCamera NormalizeSource(ParkingCamera draft, ParkingCamera? current)
    {
        string? sharedId = null, source = null;
        if (draft.ReconnectDelaySec is < 1 or > 120)
            throw new ParkingSettingsException("invalid_reconnect_delay");
        string transport = draft.Transport?.Trim().ToLowerInvariant() ?? "";
        if (transport is not ("tcp" or "udp")) throw new ParkingSettingsException("invalid_transport");
        switch (draft.SourceKind)
        {
            case "shared":
                sharedId = draft.SharedCameraId?.Trim();
                if (string.IsNullOrEmpty(sharedId) || _sharedCameraExists?.Invoke(sharedId) == false)
                    throw new ParkingSettingsException("shared_camera_not_found");
                break;
            case "snapshot":
            case "rtsp":
            case "usb":
                source = draft.SourceUrl?.Trim();
                if (string.IsNullOrEmpty(source) && current?.SourceKind == draft.SourceKind)
                    source = current.SourceUrl;
                bool valid = draft.SourceKind switch
                {
                    "usb" => CameraSourceAddress.IsUsb(source),
                    "rtsp" => CameraSourceAddress.IsRtsp(source),
                    _ => source is { Length: > 0 } && !source.Any(char.IsControl) &&
                        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && uri.Scheme is "http" or "https"
                };
                if (!valid) throw new ParkingSettingsException("invalid_source");
                break;
            default:
                throw new ParkingSettingsException("invalid_source_kind");
        }

        return draft with { SharedCameraId = sharedId, SourceUrl = source, Transport = transport };
    }

    private static bool ValidId(string? id) => !string.IsNullOrEmpty(id) &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private void Persist(ParkingCamera[] cameras)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, cameras, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
            _cameras = Array.AsReadOnly(cameras);
        }
        finally { File.Delete(temporary); }
    }
}
