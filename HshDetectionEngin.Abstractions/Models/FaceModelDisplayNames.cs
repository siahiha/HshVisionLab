using System.Text.Json;

namespace HshDetectionEngin;

/// <summary>Localized labels only; face model filenames remain the configuration values.</summary>
public static class FaceModelDisplayNames
{
    private sealed record LocalizedName(string Fa, string En);
    private static readonly IReadOnlyDictionary<string, LocalizedName> Names = Load();

    public static string Get(string modelFile, bool persian, bool recognitionOnly = false)
    {
        string stem = Path.GetFileNameWithoutExtension(PlateModelDisplayNames.OriginalName(modelFile));
        if (Names.TryGetValue(stem, out var name)) return persian ? name.Fa : name.En;

        string fallback = persian
            ? recognitionOnly ? "مدل شناسایی چهره" : "مدل تشخیص چهره"
            : recognitionOnly ? "Face identification model" : "Face detection model";
        return stem.Contains("int8", StringComparison.OrdinalIgnoreCase)
            ? fallback + (persian ? " کم‌حجم" : " Compact")
            : fallback;
    }

    private static IReadOnlyDictionary<string, LocalizedName> Load()
    {
        using var stream = typeof(FaceModelDisplayNames).Assembly
            .GetManifestResourceStream("HshDetectionEngin.FaceModelNames.json")
            ?? throw new InvalidOperationException("Face model display names are missing.");
        var names = JsonSerializer.Deserialize<Dictionary<string, LocalizedName>>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        return new Dictionary<string, LocalizedName>(names, StringComparer.OrdinalIgnoreCase);
    }
}
