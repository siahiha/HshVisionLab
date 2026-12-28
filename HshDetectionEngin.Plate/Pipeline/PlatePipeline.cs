using System.Diagnostics;
using System.Drawing;
using Emgu.CV;

namespace HshDetectionEngin.Plate;

/// <summary>Plate detection with an optional second-stage OCR recognizer.</summary>
internal sealed class PlatePipeline : IProcessingPipeline
{
    private sealed record CachedOcr(PlateOcrResult Result, long Timestamp);

    private sealed class TrackRead
    {
        public readonly Guid Key = Guid.NewGuid();
        public readonly PlateOcrSupplement Supplement = new();
        public int Reads;
        public PlateOcrResult? Last;
        public bool AcceptSingleFrame;
        public bool HasCompleted;
    }

    private readonly PlateProcessingOptions _options;
    private readonly int _maxFps;
    private readonly bool _trackOnly;
    private readonly YoloDetector _plateDetector;
    private readonly IPlateTextRecognizer? _ocr;
    private PlateTracker _tracker = new();
    private readonly Dictionary<int, CachedOcr> _ocrCache = [];
    private readonly Dictionary<int, TrackRead> _trackReads = [];
    private long _streamGeneration;
    private long _nextProcessTicks;
    private double _lastOcrInferenceMs;

    public string Name => "Iranian Plate Detection";
    public double LastInferenceMs => _plateDetector.LastInferenceMs + _lastOcrInferenceMs;

    public PlatePipeline(PlateProcessingOptions options, int maxFps, int threads, bool trackOnly = false)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _maxFps = maxFps;
        _trackOnly = trackOnly;
        string platePath = PlateModelPaths.Find(options.ModelFile)
            ?? throw new FileNotFoundException($"Plate model was not found: {options.ModelFile}");
        string? temporaryModel = null;
        try
        {
            if (!platePath.EndsWith(".hshmodel", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Plate models must be protected .hshmodel packages.");
            temporaryModel = SecureModelLoader.Materialize(platePath);
            _plateDetector = new YoloDetector(new YoloOptions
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

        if (trackOnly || !options.CharacterRecognitionEnabled) return;
        string ocrPath = PlateModelPaths.Find(options.CharacterModelFile)
            ?? throw new FileNotFoundException($"Plate recognition model was not found: {options.CharacterModelFile}");
        if (!ocrPath.EndsWith(".hshmodel", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Plate recognition models must be protected .hshmodel packages.");
        string ocrRuntimePath = SecureModelLoader.Materialize(ocrPath);
        try
        {
            _ocr = PlateOcrRecognizerFactory.Create(ocrRuntimePath, ocrPath, threads, options.CharacterConfidence,
                retainWeakEvidence: options.SupplementaryOcr);
        }
        finally
        {
            TryDelete(ocrRuntimePath);
        }
    }

    public PipelineResult Process(ProcessingContext context)
    {
        if (context.Image.IsEmpty) return new PipelineResult();
        if (_streamGeneration != context.StreamGeneration)
        {
            _streamGeneration = context.StreamGeneration;
            _tracker = new PlateTracker();
            _ocrCache.Clear();
            _trackReads.Clear();
        }
        int fps = Math.Max(1, _maxFps);
        long now = Stopwatch.GetTimestamp();
        if (now < _nextProcessTicks) return new PipelineResult();
        _nextProcessTicks = now + Math.Max(1, Stopwatch.Frequency / fps);
        _lastOcrInferenceMs = 0;

        var plateCrops = DetectAndTrackPlates(context, out var detectedCharacters, out bool supplementDetector);
        var results = new List<AnalysisDetection>(plateCrops.Count);
        foreach (var item in plateCrops)
        {
            Rectangle detectorBounds = Rectangle.Round(new RectangleF(item.Detection.X, item.Detection.Y, item.Detection.Width, item.Detection.Height));
            if (_trackOnly)
            {
                results.Add(new AnalysisDetection(AnalysisKind.Plate, "Tracking", item.Detection.Score, item.Bounds, item.TrackId,
                    new Dictionary<string, object?>
                    {
                        ["Accepted"] = true,
                        ["TrackPending"] = true,
                        ["OverlayThreshold"] = _options.Confidence,
                        ["PlateDetectorBounds"] = detectorBounds
                    }));
                continue;
            }

            results.Add(RecognizePlate(context, item, detectorBounds, detectedCharacters, supplementDetector, now));
        }
        return new PipelineResult { Detections = results };
    }

    private List<(PlateDetection Detection, Rectangle Bounds, int? TrackId)> DetectAndTrackPlates(
        ProcessingContext context,
        out List<PlateDetection> detectedCharacters,
        out bool supplementDetector)
    {
        // A combined model emits box and glyph scores in the same tensor.
        // Filtering glyphs with the box threshold can remove a required digit
        // even though the box itself confidently passes detection.
        supplementDetector = !_trackOnly && _ocr is null && _options.SupplementaryOcr && _plateDetector.HasCharacterClasses;
        _plateDetector.UpdateThresholds(_options.Confidence, _options.NmsIoU, _trackOnly ? null :
            supplementDetector ? Math.Min(.05f, _options.CharacterConfidence) : _options.CharacterConfidence);
        List<PlateDetection> detections = Deduplicate(_plateDetector.Detect(context.Image));
        _tracker.Update(detections, maxMisses: Math.Clamp(_options.TrackMaxMisses, 1, 60));
        var tracks = _tracker.CurrentTracks;
        if (_ocrCache.Count > 0 || _trackReads.Count > 0)
        {
            HashSet<int> activeTracks = tracks.Select(track => track.Id).ToHashSet();
            foreach (int staleId in _ocrCache.Keys.Where(id => !activeTracks.Contains(id)).ToArray())
                _ocrCache.Remove(staleId);
            foreach (int staleId in _trackReads.Keys.Where(id => !activeTracks.Contains(id)).ToArray())
                _trackReads.Remove(staleId);
        }
        List<PlateDetection> plates = detections.Where(d => PersianPlate.IsPlate(d.ClassId)).ToList();
        detectedCharacters = detections.Where(d => !PersianPlate.IsPlate(d.ClassId)).ToList();

        // A materialized crop list keeps stage two independent from frame
        // traversal and guarantees one OCR call per plate crop.
        var plateCrops = new List<(PlateDetection Detection, Rectangle Bounds, int? TrackId)>(plates.Count);
        foreach (PlateDetection plate in plates)
        {
            Rectangle bounds = ExpandBounds(plate, context.Image.Size);
            if (bounds.Width >= 12 && bounds.Height >= 6)
            {
                var match = tracks.FirstOrDefault(track => ReferenceEquals(track.Detection, plate));
                plateCrops.Add((plate, bounds, match.Detection is null ? null : match.Id));
            }
        }
        return plateCrops;
    }

    private AnalysisDetection RecognizePlate(
        ProcessingContext context, (PlateDetection Detection, Rectangle Bounds, int? TrackId) item,
        Rectangle detectorBounds, List<PlateDetection> detectedCharacters,
        bool supplementDetector, long now)
    {
        List<PlateDetection> inside = [];
        List<PlateDetection>? detectorEvidence = null;
        PlateReadFollowUp? followUp = null;
        bool? supplementaryAccepted = null;
        IReadOnlyList<PlateOcrCharacter> recognizedCharacters = Array.Empty<PlateOcrCharacter>();
        if (_plateDetector.HasCharacterClasses)
            inside = SelectDetectorCharacters(context, item.Bounds, detectedCharacters, supplementDetector, out detectorEvidence);

        string detectorText = BuildPlateText(inside);
        string text = detectorText;
        bool reliableDetectorText = IsReliableDetectorText(inside, text, _options.CharacterConfidence);
        bool boxAccepted = item.Detection.Score >= _options.Confidence;
        bool usedOcr = _ocr is not null && boxAccepted && !reliableDetectorText;
        string? fallbackReason = usedOcr && _plateDetector.HasCharacterClasses
            ? (text.Length < 8 ? "IncompleteOrLowConfidenceCharacters" : "InvalidTextFormat")
            : null;
        float detectorConfidence = inside.Count > 0 ? inside.Average(character => character.Score) : 0;
        float recognitionConfidence = detectorConfidence;
        bool canAcceptText = true;
        bool cachedOcr = false;
        PlateOcrResult? read = null;
        bool recognitionFailed = usedOcr && !TryReadOcr(context, item.Bounds, item.TrackId, now, out read, out cachedOcr);
        if (recognitionFailed)
        {
            text = "";
            recognitionConfidence = 0;
        }

        bool usesLatinAlphabet = usedOcr && _ocr!.UsesLatinAlphabet;
        if (boxAccepted && _options.SupplementaryOcr && !recognitionFailed &&
            (read is not null || _plateDetector.HasCharacterClasses))
        {
            read ??= DetectorRead(inside, detectorEvidence, item.Bounds);
            read = ReviewRead(read, item.TrackId, cachedOcr, context.CanDeferPlateReads, usesLatinAlphabet, out followUp, out bool ready);
            supplementaryAccepted = ready;
        }
        if (read is not null)
        {
            text = read.Text;
            recognitionConfidence = read.Confidence;
            canAcceptText = read.CanAcceptText;
            recognizedCharacters = read.Characters;
        }
        string? textRejection = PlateTextValidation.GetTextRejectionReason(text,
            read is not null ? recognizedCharacters.Count : inside.Count, usesLatinAlphabet, canAcceptText);
        bool finiteScores = true;
        recognitionConfidence = EvidenceConfidence(recognitionConfidence, ref finiteScores);
        bool useDetectorFallback = usedOcr && text.Length == 0 && detectorText.Length > 0;
        bool evidenceFromOcr = usedOcr && !useDetectorFallback;
        bool useReadDetails = evidenceFromOcr || (read is not null && !usedOcr && (read.IsSupplemented || text != detectorText));
        var characterDetails = BuildCharacterDetails(context, item.Bounds, useReadDetails, recognizedCharacters, inside, ref finiteScores);

        string? rejectionReason = !boxAccepted ? "LowDetectionConfidence"
            : recognitionFailed || !finiteScores || !float.IsFinite(_options.CharacterConfidence) ? "RecognitionFailed"
            : usedOcr && recognitionConfidence < _options.CharacterConfidence ? "LowRecognitionConfidence"
            : supplementaryAccepted == false && PlateTextValidation.IsValid(text, usesLatinAlphabet) ? "LowRecognitionConfidence"
            : textRejection;
        bool accepted = rejectionReason is null;
        // A rejected read still owns its same-frame evidence. Apply the
        // display fallback after validation so it cannot authorize a plate.
        if (useDetectorFallback)
        {
            text = detectorText;
            recognitionConfidence = EvidenceConfidence(detectorConfidence, ref finiteScores);
        }
        return new AnalysisDetection(
            AnalysisKind.Plate,
            string.IsNullOrWhiteSpace(text) ? "Plate" : text,
            item.Detection.Score,
            item.Bounds,
            item.TrackId,
            new Dictionary<string, object?>
            {
                ["Accepted"] = accepted,
                ["RejectionReason"] = rejectionReason,
                ["PlateReadAttempted"] = !cachedOcr && (usedOcr || _plateDetector.HasCharacterClasses),
                ["TextValid"] = textRejection is null,
                ["PlateAlphabet"] = usesLatinAlphabet && evidenceFromOcr ? "latin_plate" : "persian_plate",
                ["CharacterCount"] = text.Length,
                ["CharacterThreshold"] = _options.CharacterConfidence,
                ["PlateDetectorBounds"] = detectorBounds,
                ["PlateText"] = text,
                ["RecognitionConfidence"] = recognitionConfidence,
                ["RecognitionModel"] = Path.GetFileName(evidenceFromOcr ? _options.CharacterModelFile : _options.ModelFile),
                ["RecognitionSource"] = evidenceFromOcr ? (_plateDetector.HasCharacterClasses ? "OcrFallback" : "Ocr") : "Detector",
                ["OcrFallbackReason"] = fallbackReason,
                ["Threshold"] = _options.Confidence,
                ["OverlayThreshold"] = _options.Confidence,
                ["HasCharacterDetails"] = characterDetails.Count > 0,
                ["Characters"] = characterDetails
            })
        { PlateFollowUp = followUp };
    }

    private List<PlateDetection> SelectDetectorCharacters(
        ProcessingContext context,
        Rectangle bounds,
        List<PlateDetection> detectedCharacters,
        bool supplementDetector,
        out List<PlateDetection>? detectorEvidence)
    {
        // Prefer the combined model's existing frame output. When OCR is
        // available, weak/incomplete text goes straight to OCR rather than
        // spending another detector inference on a preprocessed crop.
        List<PlateDetection> inside = _ocr is null
            ? ReadCharacters(context.Image, bounds, detectedCharacters)
            : GetCharactersInside(detectedCharacters, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        detectorEvidence = null;
        if (supplementDetector)
        {
            detectorEvidence = inside;
            inside = inside.Where(c => c.Score >= _options.CharacterConfidence).ToList();
        }
        return inside;
    }

    private bool TryReadOcr(
        ProcessingContext context,
        Rectangle bounds,
        int? trackId,
        long now,
        out PlateOcrResult? read,
        out bool cachedOcr)
    {
        cachedOcr = false;
        try
        {
            read = ReadOcr(context.Image, bounds, trackId, now, out cachedOcr);
            return true;
        }
        catch
        {
            // Preserve the detector box for supplementary analysis even
            // when the independent recognizer cannot read this crop.
            read = null;
            return false;
        }
    }

    private static List<Dictionary<string, object?>> BuildCharacterDetails(
        ProcessingContext context,
        Rectangle plateBounds,
        bool useReadDetails,
        IReadOnlyList<PlateOcrCharacter> recognizedCharacters,
        List<PlateDetection> inside,
        ref bool finiteScores)
    {
        bool allFinite = finiteScores;
        List<Dictionary<string, object?>> characterDetails = useReadDetails
            ? recognizedCharacters.Select((character, index) => new Dictionary<string, object?>
            {
                ["index"] = index,
                ["classId"] = null,
                ["symbol"] = character.Symbol,
                ["confidence"] = EvidenceConfidence(character.Confidence, ref allFinite),
                ["bounds"] = character.Bounds is RectangleF bounds
                    ? CharacterBounds(plateBounds.Left + bounds.X + context.SourceBounds.X,
                        plateBounds.Top + bounds.Y + context.SourceBounds.Y, bounds.Width, bounds.Height)
                    : null
            }).ToList()
            : inside.Select((character, index) => new Dictionary<string, object?>
            {
                ["index"] = index,
                ["classId"] = character.ClassId,
                ["symbol"] = PersianPlate.CharOf(character.Label, character.ClassId),
                ["confidence"] = EvidenceConfidence(character.Score, ref allFinite),
                ["bounds"] = CharacterBounds(character.X + context.SourceBounds.X, character.Y + context.SourceBounds.Y,
                    character.Width, character.Height)
            }).ToList();
        finiteScores = allFinite;
        return characterDetails;
    }

    private static float EvidenceConfidence(float value, ref bool finiteScores)
    {
        if (float.IsFinite(value)) return value;
        finiteScores = false;
        return 0f;
    }

    private static PlateOcrResult DetectorRead(List<PlateDetection> strong, List<PlateDetection>? all, Rectangle crop)
    {
        PlateOcrResult FromDetections(List<PlateDetection> glyphs)
        {
            string value = BuildPlateText(glyphs);
            var characters = glyphs.Select(c => new PlateOcrCharacter(PersianPlate.CharOf(c.Label, c.ClassId), c.Score,
                new RectangleF(c.X - crop.X, c.Y - crop.Y, c.Width, c.Height))).ToArray();
            bool unknown = characters.Any(c => string.IsNullOrEmpty(c.Symbol));
            float mean = characters.Length == 0 ? 0 : characters.Average(c => c.Confidence);
            return new PlateOcrResult(value, mean, characters, !unknown) { EvidenceVeto = unknown };
        }
        var result = FromDetections(strong);
        return all is { Count: 8 } && strong.Count < 8 ? result with { WeakEvidence = FromDetections(all) } : result;
    }

    private PlateOcrResult ReviewRead(
        PlateOcrResult raw,
        int? trackId,
        bool cached,
        bool canDefer,
        bool latin,
        out PlateReadFollowUp? followUp,
        out bool ready)
    {
        followUp = null;
        float threshold = _options.CharacterConfidence;
        if (!canDefer || trackId is not int id)
        {
            var single = raw.SingleFrameCandidate(threshold, latin);
            ready = single is not null;
            return single ?? raw;
        }
        if (!_trackReads.TryGetValue(id, out TrackRead? track))
            _trackReads[id] = track = new TrackRead();
        if (!cached || track.Last is null)
        {
            var reviewed = track.Supplement.Observe(raw, threshold, latin);
            track.Reads++;
            var single = track.Reads == 1 && reviewed.SupplementState != PlateOcrSupplementState.Ready
                ? raw.SingleFrameCandidate(threshold, latin) : null;
            track.AcceptSingleFrame = single is not null;
            track.Last = single is null ? reviewed : single with { SupplementState = PlateOcrSupplementState.Pending, CanAcceptText = false };
        }
        var last = track.Last;
        ready = last.SupplementState == PlateOcrSupplementState.Ready;
        track.HasCompleted |= ready;
        followUp = new(track.Key, last.SupplementState == PlateOcrSupplementState.Pending, track.Reads == 1,
            track.AcceptSingleFrame, track.HasCompleted && !ready);
        return last;
    }

    private static Dictionary<string, object?>? CharacterBounds(float x, float y, float width, float height)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(width) || !float.IsFinite(height))
            return null;
        return new() { ["x"] = x, ["y"] = y, ["width"] = width, ["height"] = height };
    }

    private PlateOcrResult ReadOcr(Mat image, Rectangle bounds, int? trackId, long now, out bool cachedResult)
    {
        cachedResult = false;
        if (trackId is int id && _ocrCache.TryGetValue(id, out CachedOcr? cached))
        {
            int maxFps = Math.Max(0, _options.CharacterMaxFps);
            long interval = maxFps == 0 ? 0 : Math.Max(1, Stopwatch.Frequency / maxFps);
            if (maxFps > 0 && now - cached.Timestamp < interval)
            {
                cachedResult = true;
                return cached.Result;
            }
        }
        using var crop = new Mat(image, bounds);
        PlateOcrResult result = _ocr!.Read(crop);
        _lastOcrInferenceMs += _ocr.LastInferenceMs;
        if (trackId is int track) _ocrCache[track] = new CachedOcr(result, now);
        return result;
    }

    private List<PlateDetection> ReadCharacters(Mat image, Rectangle bounds, List<PlateDetection> characters)
    {
        PlatePreprocessingMode preprocessing = PlatePreprocessor.Parse(_options.Preprocessing);
        if (preprocessing == PlatePreprocessingMode.None)
            return GetCharactersInside(characters, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        using var crop = new Mat(image, bounds);
        using var prepared = PlatePreprocessor.Apply(crop, preprocessing);
        float scaleX = bounds.Width / (float)prepared.Width;
        float scaleY = bounds.Height / (float)prepared.Height;
        return _plateDetector.Detect(prepared)
            .Where(d => !PersianPlate.IsPlate(d.ClassId))
            .Select(d => d with
            {
                X = bounds.X + d.X * scaleX,
                Y = bounds.Y + d.Y * scaleY,
                Width = d.Width * scaleX,
                Height = d.Height * scaleY
            })
            .ToList();
    }

    private static bool IsReliableDetectorText(List<PlateDetection> characters, string text, float threshold) =>
        PersianPlate.IsValidIranianPlate(text) && characters.Count == 8 &&
        characters.All(character => float.IsFinite(character.Score) && character.Score >= threshold &&
            !string.IsNullOrEmpty(PersianPlate.CharOf(character.Label, character.ClassId)));

    private static Rectangle ExpandBounds(PlateDetection plate, Size imageSize)
    {
        int mx = Math.Max(2, (int)(plate.Width * .05f));
        int my = Math.Max(2, (int)(plate.Height * .10f));
        int x0 = Math.Clamp((int)plate.X - mx, 0, imageSize.Width - 1);
        int y0 = Math.Clamp((int)plate.Y - my, 0, imageSize.Height - 1);
        int x1 = Math.Clamp((int)(plate.X + plate.Width) + mx, 1, imageSize.Width);
        int y1 = Math.Clamp((int)(plate.Y + plate.Height) + my, 1, imageSize.Height);
        return Rectangle.FromLTRB(x0, y0, x1, y1);
    }

    private static List<PlateDetection> Deduplicate(List<PlateDetection> detections)
    {
        var result = new List<PlateDetection>(detections.Count);
        foreach (PlateDetection detection in detections.OrderByDescending(x => x.Score))
            if (!result.Any(other => other.ClassId == detection.ClassId && IoU(other, detection) >= .55f))
                result.Add(detection);
        return result;
    }

    private static List<PlateDetection> GetCharactersInside(List<PlateDetection> chars, int x0, int y0, int x1, int y1) =>
        chars.Where(c =>
{
    float x = c.X + c.Width / 2f, y = c.Y + c.Height / 2f;
    return x >= x0 && x <= x1 && y >= y0 && y <= y1;
}).ToList();

    internal static string BuildPlateText(List<PlateDetection> characters)
    {
        if (characters.Count == 0) return string.Empty;
        characters.Sort((a, b) => (a.X + a.Width / 2f).CompareTo(b.X + b.Width / 2f));
        return string.Concat(characters.Select(c => PersianPlate.CharOf(c.Label, c.ClassId)));
    }

    private static float IoU(PlateDetection a, PlateDetection b)
    {
        float ax2 = a.X + a.Width, ay2 = a.Y + a.Height, bx2 = b.X + b.Width, by2 = b.Y + b.Height;
        float x1 = Math.Max(a.X, b.X), y1 = Math.Max(a.Y, b.Y), x2 = Math.Min(ax2, bx2), y2 = Math.Min(ay2, by2);
        float width = Math.Max(0, x2 - x1), height = Math.Max(0, y2 - y1), intersection = width * height;
        float union = a.Width * a.Height + b.Width * b.Height - intersection;
        return union <= 0 ? 0 : intersection / union;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        _ocr?.Dispose();
        _plateDetector.Dispose();
        _ocrCache.Clear();
        _trackReads.Clear();
    }
}
