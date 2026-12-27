using System.Text.Json;

namespace HshDetectionEngin.Plate;

internal static class PlateOcrLabels
{
    internal static string[] LoadOrDefault(string modelPath, string[] fallbackLabels)
    {
        string sidecar = Path.ChangeExtension(modelPath, ".labels.json");
        if (!File.Exists(sidecar)) return fallbackLabels;
        try
        {
            string[]? labels = JsonSerializer.Deserialize<string[]>(File.ReadAllText(sidecar));
            return labels is { Length: > 0 } ? labels : fallbackLabels;
        }
        catch
        {
            return fallbackLabels;
        }
    }
}
