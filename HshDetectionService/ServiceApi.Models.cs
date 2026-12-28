using HshDetectionEngin;
using HshDetectionEngin.Face;
using HshDetectionEngin.Plate;

namespace HshDetectionService;

public static partial class ServiceApi
{
    private static void MapModelCatalog(WebApplication app)
    {
        app.MapGet("/api/v1/service/models", () =>
        {
            // Keep the web catalog in sync with CameraSettingsForm. Models can live
            // beside the executable, in the legacy Modules folder, or in the
            // project module folders while running from a Debug output directory.
            var vehicleModels = VehicleModelCatalog.Enumerate();
            var files = EnumerateModelFiles("Plate", "HshDetectionEngin.Plate")
                .Select(path => new { path, module = "Plate" })
                .Concat(EnumerateModelFiles("Face", "HshDetectionEngin.Face")
                    .Select(path => new { path, module = "Face" }))
                .Concat(EnumerateModelFiles("Palm", "HshDetectionEngin.Palm")
                    .Select(path => new { path, module = "Palm" }))
                .Concat(vehicleModels.Select(model => new { path = model.Path, module = model.Capability }));

            var models = files
                .Select(item =>
                {
                    string name = Path.ChangeExtension(Path.GetFileName(item.path), ".onnx");
                    string capability = item.module is "VehicleColor" or "VehicleDetection" ? item.module : item.module == "Plate"
                        ? (PlateOcrModelCatalog.IsOcrModel(item.path) ? "PlateRecognition" : "Plate")
                        : item.module == "Face"
                            ? name.Contains("sface", StringComparison.OrdinalIgnoreCase)
                                ? "FaceRecognition"
                                : name.Contains("yunet", StringComparison.OrdinalIgnoreCase)
                                    ? "FaceDetection"
                                    : "Face"
                            : name.Contains("ccnet", StringComparison.OrdinalIgnoreCase) || name.Contains("ppnet", StringComparison.OrdinalIgnoreCase)
                                ? "PalmRecognition"
                                : "PalmDetection";
                    int[] inputSizes;
                    if (item.module == "Plate" && capability == "Plate")
                    {
                        // Do not construct an ONNX InferenceSession inside an
                        // HTTP request. Model catalog metadata is requested by
                        // the UI during startup and must remain responsive
                        // while cameras are running.
                        inputSizes = PlateModelInspector.GetCatalogSquareInputSizes(name).ToArray();
                    }
                    else if (capability == "FaceDetection")
                    {
                        inputSizes = [FaceModelInspector.GetCatalogSquareInputSize(name)];
                    }
                    else if (capability == "PalmDetection")
                    {
                        inputSizes = [name.Contains("rtmdet", StringComparison.OrdinalIgnoreCase) ? 320 : 192];
                    }
                    else
                    {
                        inputSizes = [];
                    }
                    PlateOcrModelCatalog.TryDescribe(item.path, out PlateOcrModelDescriptor? ocrDescriptor);
                    var vehicleModel = item.module is "VehicleColor" or "VehicleDetection"
                        ? vehicleModels.FirstOrDefault(m => m.Path == item.path) : null;
                    return new
                    {
                        name,
                        relativePath = Path.GetRelativePath(AppContext.BaseDirectory, item.path).Replace('\\', '/'),
                        module = item.module,
                        capability,
                        detectorKind = capability == "PalmDetection"
                            ? (name.Contains("rtmdet", StringComparison.OrdinalIgnoreCase) || name.Contains("hand", StringComparison.OrdinalIgnoreCase) ? "RTMDet" : "BlazePalm")
                            : null,
                        ocrDecoder = ocrDescriptor?.Decoder,
                        ocrAlphabet = ocrDescriptor?.Alphabet,
                        colorContract = vehicleModel?.ColorContract,
                        inputWidth = vehicleModel?.InputWidth,
                        inputHeight = vehicleModel?.InputHeight,
                        inputSizes,
                        packaged = true
                    };
                })
                .GroupBy(item => $"{item.module}:{item.name}", StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(item => item.module)
                .ThenBy(item => item.name)
                .ToArray();
            return Results.Ok(models);
        });
    }

    private static IEnumerable<string> EnumerateModelFiles(string capability, string projectDirectory, bool includeSharedModels = false)
    {
        var directories = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Models", capability),
            Path.Combine(AppContext.BaseDirectory, "Modules", capability, "Models")
        };
        if (includeSharedModels)
            directories.Add(Path.Combine(AppContext.BaseDirectory, "Models"));

        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        for (int i = 0; i < 7 && directory is not null; i++, directory = directory.Parent)
        {
            directories.Add(Path.Combine(directory.FullName, projectDirectory, "Models"));
        }

        return directories
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .SelectMany(path => Directory.EnumerateFiles(path, "*.hshmodel", SearchOption.TopDirectoryOnly))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
