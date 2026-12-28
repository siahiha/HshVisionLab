namespace HshDetectionEngin.Plate;

internal static class PlatePipelineModelFactory
{
    internal static IPlateDetector CreateDetector(PlateProcessingOptions options, int threads)
    {
        string platePath = PlateModelPaths.Find(options.ModelFile)
            ?? throw new FileNotFoundException($"Plate model was not found: {options.ModelFile}");
        string? temporaryModel = null;
        try
        {
            if (!platePath.EndsWith(".hshmodel", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Plate models must be protected .hshmodel packages.");
            temporaryModel = SecureModelLoader.Materialize(platePath);
            return new YoloDetector(new YoloOptions
            {
                ModelPath = temporaryModel,
                InputWidth = options.InputSize,
                InputHeight = options.InputSize,
                ConfThreshold = options.Confidence,
                NmsIoUThreshold = options.NmsIoU,
                IntraOpThreads = threads,
                AutoOptimizeModel = false
            });
        }
        finally
        {
            if (temporaryModel is not null) TryDelete(temporaryModel);
        }
    }

    internal static IPlateTextRecognizer CreateRecognizer(PlateProcessingOptions options, int threads)
    {
        string ocrPath = PlateModelPaths.Find(options.CharacterModelFile)
            ?? throw new FileNotFoundException($"Plate recognition model was not found: {options.CharacterModelFile}");
        if (!ocrPath.EndsWith(".hshmodel", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Plate recognition models must be protected .hshmodel packages.");
        string ocrRuntimePath = SecureModelLoader.Materialize(ocrPath);
        try
        {
            return PlateOcrRecognizerFactory.Create(ocrRuntimePath, ocrPath, threads, options.CharacterConfidence,
                retainWeakEvidence: options.SupplementaryOcr);
        }
        finally
        {
            TryDelete(ocrRuntimePath);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
