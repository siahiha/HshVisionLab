using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;

namespace HshDetectionEngin;

internal sealed class CameraHistoryArchive : ICameraHistoryArchive
{
    private const int MaxEntriesPerCamera = 100;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };
    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "history-archive.json");

    internal static CameraHistoryArchive Instance { get; } = new();

    private CameraHistoryArchive() { }

    private sealed class Entry
    {
        public string CameraId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public float Confidence { get; set; }
        public DateTime Timestamp { get; set; }
        public string OwnerKey { get; set; } = string.Empty;
        public int? TrackId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string? IdentityId { get; set; }
        public float Similarity { get; set; }
        public int PersonNumber { get; set; }
        public bool IsUnknown { get; set; }
        public bool Recognized { get; set; }
        public string CropBase64 { get; set; } = string.Empty;
    }

    public bool TryAppendPlate(string cameraId, CameraRuntime.HistoryItem item)
    {
        return TryAppend(new Entry
        {
            CameraId = cameraId,
            Kind = "Plate",
            Text = item.Text,
            Label = item.Text,
            Confidence = item.Confidence,
            Timestamp = item.Timestamp,
            OwnerKey = item.OwnerKey,
            CropBase64 = EncodeCrop(item.Crop)
        });
    }

    public bool TryAppendAnalysis(string cameraId, CameraRuntime.AnalysisHistoryItem item)
    {
        AnalysisDetection detection = item.Detection;
        string? identityId = detection.Metadata?.TryGetValue("IdentityId", out object? identityValue) == true
            ? identityValue as string
            : null;
        return TryAppend(new Entry
        {
            CameraId = cameraId,
            Kind = detection.Kind.ToString(),
            Label = detection.Label,
            Confidence = detection.Confidence,
            Timestamp = item.Timestamp,
            OwnerKey = GetOwnerKey(detection),
            TrackId = detection.TrackId,
            X = detection.Bounds.X,
            Y = detection.Bounds.Y,
            Width = detection.Bounds.Width,
            Height = detection.Bounds.Height,
            IdentityId = identityId,
            Similarity = GetFloat(detection, "Similarity"),
            PersonNumber = GetInt(detection, "PersonNumber"),
            IsUnknown = GetBool(detection, "IsUnknown"),
            Recognized = GetBool(detection, "Recognized"),
            CropBase64 = EncodeCrop(item.Crop)
        });
    }

    public bool TryAppendFace(string cameraId, CameraRuntime.AnalysisHistoryItem item) => TryAppendAnalysis(cameraId, item);

    public IReadOnlyList<CameraRuntime.HistoryItem> LoadPlate(string cameraId)
    {
        lock (Gate)
        {
            return ReadEntries()
                .Where(entry => entry.CameraId == cameraId && entry.Kind == "Plate")
                .OrderByDescending(entry => entry.Timestamp)
                .Select(entry => DecodeCrop(entry.CropBase64) is Bitmap crop
                    ? new CameraRuntime.HistoryItem(crop, entry.Text, entry.Confidence, entry.Timestamp, entry.OwnerKey)
                    : null)
                .Where(item => item is not null)
                .Cast<CameraRuntime.HistoryItem>()
                .ToArray();
        }
    }

    public IReadOnlyList<CameraRuntime.AnalysisHistoryItem> LoadAnalysis(string cameraId, AnalysisKind? kind = null)
    {
        lock (Gate)
        {
            return ReadEntries()
                .Where(entry => entry.CameraId == cameraId && (kind is null || entry.Kind == kind.Value.ToString()))
                .OrderByDescending(entry => entry.Timestamp)
                .Select(entry =>
                {
                    Bitmap? crop = DecodeCrop(entry.CropBase64);
                    if (crop is null) return null;
                    AnalysisKind detectionKind = Enum.TryParse<AnalysisKind>(entry.Kind, true, out AnalysisKind parsed)
                        ? parsed
                        : AnalysisKind.Face;
                    var metadata = new Dictionary<string, object?>
                    {
                        ["IdentityId"] = entry.IdentityId,
                        ["Similarity"] = entry.Similarity,
                        ["PersonNumber"] = entry.PersonNumber,
                        ["IsUnknown"] = entry.IsUnknown,
                        ["Recognized"] = entry.Recognized,
                        ["Accepted"] = true
                    };
                    var detection = new AnalysisDetection(
                        detectionKind,
                        entry.Label,
                        entry.Confidence,
                        new Rectangle(entry.X, entry.Y, entry.Width, entry.Height),
                        entry.TrackId,
                        metadata);
                    return new CameraRuntime.AnalysisHistoryItem(crop, detection, entry.Timestamp);
                })
                .Where(item => item is not null)
                .Cast<CameraRuntime.AnalysisHistoryItem>()
                .ToArray();
        }
    }

    public IReadOnlyList<CameraRuntime.AnalysisHistoryItem> LoadFace(string cameraId) => LoadAnalysis(cameraId, AnalysisKind.Face);

    public IReadOnlyList<CameraRuntime.AnalysisHistoryItem> LoadPalm(string cameraId) => LoadAnalysis(cameraId, AnalysisKind.Palm);

    public void Remove(string cameraId, DateTime? fromUtc, DateTime? toUtc)
    {
        lock (Gate)
        {
            List<Entry> entries = ReadEntries().ToList();
            entries.RemoveAll(entry => entry.CameraId == cameraId &&
                (!fromUtc.HasValue || entry.Timestamp.ToUniversalTime() >= fromUtc.Value) &&
                (!toUtc.HasValue || entry.Timestamp.ToUniversalTime() <= toUtc.Value));
            WriteEntries(entries);
        }
    }

    private static bool TryAppend(Entry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.CropBase64)) return false;
        lock (Gate)
        {
            try
            {
                List<Entry> entries = ReadEntries().ToList();
                entries.Add(entry);
                List<Entry> cameraEntries = entries
                    .Where(item => item.CameraId == entry.CameraId)
                    .OrderByDescending(item => item.Timestamp)
                    .Take(MaxEntriesPerCamera)
                    .ToList();
                entries.RemoveAll(item => item.CameraId == entry.CameraId);
                entries.AddRange(cameraEntries);

                WriteEntries(entries);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private static IReadOnlyList<Entry> ReadEntries()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FilePath), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void WriteEntries(IReadOnlyList<Entry> entries)
    {
        string path = FilePath;
        string tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(entries, JsonOptions), Encoding.UTF8);
        File.Move(tempPath, path, true);
    }

    private static string EncodeCrop(Bitmap bitmap)
    {
        try
        {
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Jpeg);
            return Convert.ToBase64String(stream.ToArray());
        }
        catch
        {
            return string.Empty;
        }
    }

    private static Bitmap? DecodeCrop(string value)
    {
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(value));
            using var source = new Bitmap(stream);
            return new Bitmap(source);
        }
        catch
        {
            return null;
        }
    }

    private static string GetOwnerKey(AnalysisDetection detection)
    {
        string roi = detection.Metadata?.TryGetValue("RoiName", out object? roiValue) == true &&
            roiValue is string roiName && !string.IsNullOrWhiteSpace(roiName)
            ? roiName
            : "camera-default";
        string processing = detection.Metadata?.TryGetValue("ProcessingItemId", out object? processingValue) == true &&
            processingValue is string processingId && !string.IsNullOrWhiteSpace(processingId)
            ? processingId
            : "camera-default";
        return $"{roi}:{processing}";
    }

    private static float GetFloat(AnalysisDetection detection, string key) =>
        detection.Metadata?.TryGetValue(key, out object? value) == true && value is not null
            ? Convert.ToSingle(value, System.Globalization.CultureInfo.InvariantCulture)
            : 0f;

    private static int GetInt(AnalysisDetection detection, string key) =>
        detection.Metadata?.TryGetValue(key, out object? value) == true && value is not null
            ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)
            : 0;

    private static bool GetBool(AnalysisDetection detection, string key) =>
        detection.Metadata?.TryGetValue(key, out object? value) == true && value is bool flag && flag;
}
