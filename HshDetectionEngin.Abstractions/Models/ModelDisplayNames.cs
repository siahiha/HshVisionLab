using System.Text.Json;

namespace HshDetectionEngin;

/// <summary>Shared display labels; model/configuration identities are never replaced.</summary>
public static class ModelDisplayNames
{
    private sealed record LocalizedName(string Fa, string En, string Capability);
    private static readonly IReadOnlyDictionary<string, LocalizedName> Names = Load();

    public static string OriginalName(string modelFile) => PlateModelDisplayNames.OriginalName(modelFile);

    public static string Get(string modelFile, bool persian, string capability)
    {
        string kind = capability.ToLowerInvariant();
        if (kind is "plate" or "platerecognition")
            return PlateModelDisplayNames.Get(modelFile, persian, kind == "platerecognition");
        if (kind is "facedetection" or "facerecognition")
            return FaceModelDisplayNames.Get(modelFile, persian, kind == "facerecognition");

        string stem = Path.GetFileNameWithoutExtension(OriginalName(modelFile));
        if (Names.TryGetValue(stem, out var name) && string.Equals(name.Capability, capability, StringComparison.OrdinalIgnoreCase))
            return persian ? name.Fa : name.En;
        var fallback = kind switch
        {
            "palmdetection" => (Fa: "مدل تشخیص کف دست", En: "Palm detection model"),
            "palmrecognition" => (Fa: "مدل شناسایی کف دست", En: "Palm identification model"),
            "vehicledetection" => (Fa: "مدل تشخیص اشیا", En: "Object detection model"),
            "vehiclecolor" => (Fa: "مدل تشخیص رنگ", En: "Color detection model"),
            _ => (Fa: "مدل", En: "Model")
        };
        string label = persian ? fallback.Fa : fallback.En;
        return stem.Contains("int8", StringComparison.OrdinalIgnoreCase)
            ? label + (persian ? " کم‌حجم" : " Compact") : label;
    }

    private static IReadOnlyDictionary<string, LocalizedName> Load()
    {
        using var stream = typeof(ModelDisplayNames).Assembly
            .GetManifestResourceStream("HshDetectionEngin.PalmVehicleModelNames.json")
            ?? throw new InvalidOperationException("Model display names are missing.");
        var names = JsonSerializer.Deserialize<Dictionary<string, LocalizedName>>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        return new Dictionary<string, LocalizedName>(names, StringComparer.OrdinalIgnoreCase);
    }
}
