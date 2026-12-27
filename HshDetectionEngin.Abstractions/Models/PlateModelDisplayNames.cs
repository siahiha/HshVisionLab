using System.Text.Json;

namespace HshDetectionEngin;

/// <summary>Localized labels only; model filenames remain the configuration values.</summary>
public static class PlateModelDisplayNames
{
    private sealed record LocalizedName(string Fa, string En);

    private static readonly IReadOnlyDictionary<string, LocalizedName> Names = Load();

    /// <summary>Filename only, for the explicitly requested delayed model tooltip.</summary>
    public static string OriginalName(string modelFile)
        => Path.GetFileName(modelFile.Split('?', '#')[0].Replace('\\', '/'));

    public static string Get(string modelFile, bool persian, bool recognitionOnly = false)
    {
        string stem = Path.GetFileNameWithoutExtension(modelFile.Replace('\\', '/'));
        if (Names.TryGetValue(stem, out var name)) return persian ? name.Fa : name.En;

        // A missing/custom model must not expose a filename or private path in the UI.
        string fallback = persian
            ? recognitionOnly ? "نویسه‌خوان" : "مدل پلاک"
            : recognitionOnly ? "Character reader" : "Plate model";
        return stem.Contains("int8", StringComparison.OrdinalIgnoreCase)
            ? fallback + (persian ? " کم‌حجم" : " Compact")
            : fallback;
    }

    private static IReadOnlyDictionary<string, LocalizedName> Load()
    {
        using var stream = typeof(PlateModelDisplayNames).Assembly
            .GetManifestResourceStream("HshDetectionEngin.PlateModelNames.json")
            ?? throw new InvalidOperationException("Plate model display names are missing.");
        var names = JsonSerializer.Deserialize<Dictionary<string, LocalizedName>>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        return new Dictionary<string, LocalizedName>(names, StringComparer.OrdinalIgnoreCase);
    }
}
