using Emgu.CV;

namespace HshDetectionEngin.Plate;

internal sealed class PlateCompletionRecognizer(RecognitionDefinition definition, IPlateTextRecognizer ocr) : IRecognitionProcessor
{
    private readonly IPlateTextRecognizer _ocr = ocr;
    private readonly RecognitionDefinition _definition = definition;

    public PlateCompletionRecognizer(RecognitionDefinition definition) : this(definition, LoadRecognizer(definition)) { }

    private static IPlateTextRecognizer LoadRecognizer(RecognitionDefinition definition)
    {
        string path = PlateModelPaths.Find(definition.ModelFile) ?? throw new FileNotFoundException("OCR model not found.", definition.ModelFile);
        string temporary = SecureModelLoader.Materialize(path);
        try
        {
            return PlateOcrRecognizerFactory.Create(temporary, path, definition.Threads, definition.Confidence, definition.SupplementaryOcr);
        }
        finally { try { File.Delete(temporary); } catch { } }
    }

    public AnalysisDetection? Complete(Mat crop, AnalysisDetection detection)
    {
        var result = _ocr.Read(crop);
        if (!result.CanAcceptText || !float.IsFinite(result.Confidence) || result.Confidence < _definition.Confidence ||
            !PlateTextValidation.IsValid(result.Text, _ocr.UsesLatinAlphabet)) return null;
        return BuildDetection(detection, result, null);
    }

    public ITrackRecognitionSession? CreateTrackSession() => _definition.SupplementaryOcr ? new Session(this) : null;

    private sealed class Session(PlateCompletionRecognizer owner) : ITrackRecognitionSession
    {
        private readonly PlateOcrSupplement _supplement = new();
        private bool _hasRead;

        public TrackRecognitionRead Read(Mat crop, AnalysisDetection detection)
        {
            var fresh = owner._ocr.Read(crop);
            float threshold = owner._definition.Confidence;
            bool latin = owner._ocr.UsesLatinAlphabet;
            var result = _supplement.Observe(fresh, threshold, latin);
            var candidate = _hasRead ? null : fresh.SingleFrameCandidate(threshold, latin);
            _hasRead = true;
            if (result.SupplementState == PlateOcrSupplementState.Ready)
                return new(owner.BuildDetection(detection, result, null));

            string reason = PlateTextValidation.IsValid(result.Text, latin)
                ? "LowRecognitionConfidence"
                : PlateTextValidation.GetTextRejectionReason(result.Text, result.Characters.Count, latin, fresh.CanAcceptText) ?? "IncompleteText";
            bool pending = result.SupplementState == PlateOcrSupplementState.Pending || candidate is not null;
            return new(owner.BuildDetection(detection, result, reason), pending,
                candidate is not null ? owner.BuildDetection(detection, candidate, null) : null);
        }
    }

    private AnalysisDetection BuildDetection(AnalysisDetection detection, PlateOcrResult result, string? rejection)
    {
        var metadata = detection.Metadata is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(detection.Metadata);
        metadata["Accepted"] = rejection is null;
        metadata["PlateText"] = result.Text;
        metadata["TextValid"] = rejection is null;
        metadata["PlateAlphabet"] = _ocr.UsesLatinAlphabet ? "latin_plate" : "persian_plate";
        metadata["RecognitionConfidence"] = float.IsFinite(result.Confidence) ? result.Confidence : 0f;
        metadata["RecognitionModel"] = _definition.ModelFile;
        if (_definition.SupplementaryOcr)
        {
            metadata["RejectionReason"] = rejection;
            metadata["PlateReadAttempted"] = true;
            metadata["RecognitionSource"] = "Ocr";
            metadata["CharacterCount"] = result.Characters.Count;
            metadata["CharacterThreshold"] = _definition.Confidence;
            metadata.TryAdd("Threshold", metadata.GetValueOrDefault("OverlayThreshold"));
        }
        metadata["HasCharacterDetails"] = result.Characters.Count > 0;
        metadata["Characters"] = result.Characters.Select((c, i) => new Dictionary<string, object?>
        {
            ["index"] = i,
            ["symbol"] = c.Symbol,
            ["confidence"] = float.IsFinite(c.Confidence) ? c.Confidence : 0f,
            ["classId"] = null,
            ["bounds"] = c.Bounds is System.Drawing.RectangleF b ? new Dictionary<string, object?>
            { ["x"] = detection.Bounds.X + b.X, ["y"] = detection.Bounds.Y + b.Y, ["width"] = b.Width, ["height"] = b.Height } : null
        }).ToList();
        return detection with { Label = rejection is null ? result.Text : "Unknown", Metadata = metadata };
    }

    public void Dispose() => _ocr.Dispose();
}
