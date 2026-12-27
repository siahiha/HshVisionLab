using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Util;
using Microsoft.ML.OnnxRuntime;

namespace HshDetectionEngin.Plate;

internal sealed class SatpaYoloPlateRecognizer : IPlateTextRecognizer
{
    private const int InputWidth = 384;
    private const int InputHeight = 128;
    private const int PlaneSize = InputWidth * InputHeight;
    private const int PersianPlateLength = 8;
    private const int MaxCandidates = 256;
    private const float NmsThreshold = 0.5f;

    private static readonly Size InputSize = new(InputWidth, InputHeight);
    private static readonly int[] BgrToPlanarRgb = [2, 0, 1, 1, 0, 2];
    private static readonly PlateOcrResult Empty = new(string.Empty, 0);

    private readonly InferenceSession _session;
    private readonly IReadOnlyCollection<string> _outputNames;
    private readonly string?[] _labels;
    private readonly int _anchorCount;
    private readonly float _confidence;
    private readonly bool _retainWeakEvidence;
    private readonly float[] _inputBuffer = new float[3 * PlaneSize];
    private readonly OrtValue _inputTensor;
    private readonly RunOptions _runOptions;
    private readonly Dictionary<string, OrtValue> _inputs;
    private readonly Mat _bgr;
    private readonly Mat _resized;
    private readonly Mat[] _planes = new Mat[3];
    private readonly Mat[] _floatPlanes = new Mat[3];
    private readonly VectorOfMat _sourcePlanes;
    private readonly VectorOfMat _destinationPlanes;
    private readonly PriorityQueue<CharacterBox, (float Score, bool Unknown)> _candidates = new(MaxCandidates);
    private readonly CharacterBox[] _ranked = new CharacterBox[MaxCandidates];
    private readonly List<CharacterBox> _selected = new(MaxCandidates);

    public double LastInferenceMs { get; private set; }
    public bool UsesLatinAlphabet { get; }

    public SatpaYoloPlateRecognizer(
        string modelPath,
        string catalogPath,
        PlateOcrModelDescriptor descriptor,
        int intraOpThreads,
        float confidence,
        bool retainWeakEvidence = false)
    {
        UsesLatinAlphabet = string.Equals(descriptor.Alphabet, "latin_plate", StringComparison.OrdinalIgnoreCase);
        if (!UsesLatinAlphabet && !string.Equals(descriptor.Alphabet, "persian_plate", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsupported Satpa OCR alphabet.");
        if (descriptor.InputWidth != InputWidth || descriptor.InputHeight != InputHeight)
            throw new InvalidDataException("Satpa OCR expects a 384×128 input.");
        if (!float.IsFinite(confidence))
            throw new ArgumentOutOfRangeException(nameof(confidence));
        _confidence = retainWeakEvidence ? Math.Clamp(confidence, 0f, 1f) : Math.Clamp(confidence, 0.05f, 0.95f);
        _retainWeakEvidence = retainWeakEvidence;
        _labels = LoadLabels(catalogPath, UsesLatinAlphabet ? 35 : 34);

        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            InterOpNumThreads = 1,
            IntraOpNumThreads = Math.Max(1, intraOpThreads),
            EnableMemoryPattern = true
        };

        _session = new InferenceSession(modelPath, options);
        try
        {
            if (_session.InputMetadata.Count != 1 || _session.OutputMetadata.Count != 1)
                throw new InvalidDataException("Satpa OCR expects one input and one output tensor.");

            var (inputName, input) = _session.InputMetadata.Single();
            if (input.ElementType != typeof(float) || !input.Dimensions.SequenceEqual([1, 3, InputHeight, InputWidth]))
                throw new InvalidDataException("Invalid Satpa OCR input tensor.");

            var output = _session.OutputMetadata.Values.Single();
            int[] dimensions = output.Dimensions;
            if (output.ElementType != typeof(float) || dimensions.Length != 3 || dimensions[0] != 1 ||
                dimensions[1] != _labels.Length + 4 || dimensions[2] <= 0)
                throw new InvalidDataException("Invalid Satpa OCR output tensor or class-label count.");

            _anchorCount = dimensions[2];
            _outputNames = _session.OutputNames;
            _inputTensor = OrtValue.CreateTensorValueFromMemory(_inputBuffer, [1, 3, InputHeight, InputWidth]);
            _inputs = new Dictionary<string, OrtValue>(1) { [inputName] = _inputTensor };
            _runOptions = new RunOptions();

            _bgr = new Mat(InputHeight, InputWidth, DepthType.Cv8U, 3);
            _resized = new Mat();
            for (int channel = 0; channel < 3; channel++)
            {
                _planes[channel] = new Mat(InputHeight, InputWidth, DepthType.Cv8U, 1);
                _floatPlanes[channel] = new Mat(InputHeight, InputWidth, DepthType.Cv32F, 1);
            }
            _sourcePlanes = new VectorOfMat(_bgr);
            _destinationPlanes = new VectorOfMat(_planes[0], _planes[1], _planes[2]);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public PlateOcrResult Read(Mat crop)
    {
        if (crop.IsEmpty || crop.Depth != DepthType.Cv8U || crop.NumberOfChannels is not (1 or 3 or 4))
        {
            LastInferenceMs = 0;
            return Empty;
        }

        PrepareInput(crop);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var outputs = _session.Run(_runOptions, _inputs, _outputNames);
            return Decode(outputs.First().GetTensorDataAsSpan<float>(), crop.Size);
        }
        finally
        {
            LastInferenceMs = stopwatch.Elapsed.TotalMilliseconds;
        }
    }

    private void PrepareInput(Mat crop)
    {
        if (crop.NumberOfChannels == 3)
        {
            CvInvoke.Resize(crop, _bgr, InputSize, 0, 0, Inter.Linear);
        }
        else
        {
            CvInvoke.Resize(crop, _resized, InputSize, 0, 0, Inter.Linear);
            CvInvoke.CvtColor(_resized, _bgr,
                crop.NumberOfChannels == 1 ? ColorConversion.Gray2Bgr : ColorConversion.Bgra2Bgr);
        }

        CvInvoke.MixChannels(_sourcePlanes, _destinationPlanes, BgrToPlanarRgb);
        for (int channel = 0; channel < 3; channel++)
        {
            _planes[channel].ConvertTo(_floatPlanes[channel], DepthType.Cv32F, 1.0 / 255.0, 0);
            Marshal.Copy(_floatPlanes[channel].DataPointer, _inputBuffer, channel * PlaneSize, PlaneSize);
        }
    }

    private PlateOcrResult Decode(ReadOnlySpan<float> values, Size cropSize)
    {
        _candidates.Clear();
        if (values.Length != (long)_anchorCount * (_labels.Length + 4))
            return Empty;

        CollectCandidates(values, cropSize, _retainWeakEvidence ? Math.Min(_confidence, .05f) : _confidence);
        int count = _candidates.Count;
        for (int index = count - 1; index >= 0; index--)
            _ranked[index] = _candidates.Dequeue();

        return ReadRanked(_ranked.AsSpan(0, count), _selected, _labels, UsesLatinAlphabet, _confidence, _retainWeakEvidence);
    }

    internal static PlateOcrResult ReadRanked(
        ReadOnlySpan<CharacterBox> ranked,
        List<CharacterBox> selected,
        string?[] labels,
        bool usesLatinAlphabet,
        float confidence,
        bool retainWeakEvidence)
    {
        int strong = ranked.Length;
        while (strong > 0 && ranked[strong - 1].Score < confidence) strong--;
        var primary = SelectCharacters(ranked[..strong], selected, labels, usesLatinAlphabet);
        if (!retainWeakEvidence || strong == ranked.Length || primary.EvidenceVeto || primary.IsComplete(usesLatinAlphabet))
            return primary;
        return primary with { WeakEvidence = SelectCharacters(ranked, selected, labels, usesLatinAlphabet, strictEvidence: true) };
    }

    internal static PlateOcrResult SelectCharacters(
        ReadOnlySpan<CharacterBox> ranked,
        List<CharacterBox> selected,
        string?[] labels,
        bool usesLatinAlphabet,
        bool strictEvidence = false)
    {
        bool unknownGlyph = false;
        selected.Clear();
        foreach (CharacterBox candidate in ranked)
        {
            if (IsDuplicate(candidate.Bounds, selected)) continue;

            // Unknown boxes participate in NMS and veto acceptance. Other
            // legible glyphs still belong to this crop's rejected evidence.
            if (string.IsNullOrWhiteSpace(labels[candidate.ClassId])) unknownGlyph = true;
            selected.Add(candidate);
        }

        if (unknownGlyph) selected.RemoveAll(box => string.IsNullOrWhiteSpace(labels[box.ClassId]));
        if (selected.Count == 0) return unknownGlyph ? Empty with { EvidenceVeto = true } : Empty;
        bool excess = strictEvidence && selected.Count > (usesLatinAlphabet ? PlateTextValidation.MaximumLatinLength : PersianPlateLength);
        if (!unknownGlyph && !usesLatinAlphabet && selected.Count > PersianPlateLength)
            selected.RemoveRange(PersianPlateLength, selected.Count - PersianPlateLength);

        selected.Sort(static (a, b) => a.CenterX.CompareTo(b.CenterX));
        var characters = selected.Select(box => new PlateOcrCharacter(labels[box.ClassId]!, box.Score, box.Bounds)).ToArray();
        return new PlateOcrResult(
            string.Concat(characters.Select(character => character.Symbol)),
            characters.Average(character => character.Confidence),
            characters,
            CanAcceptText: !unknownGlyph && (usesLatinAlphabet || characters.Length == PersianPlateLength))
        { EvidenceVeto = unknownGlyph || excess };
    }

    private void CollectCandidates(ReadOnlySpan<float> values, Size cropSize, float cutoff)
    {
        float scaleX = (float)cropSize.Width / InputWidth;
        float scaleY = (float)cropSize.Height / InputHeight;
        for (int anchor = 0; anchor < _anchorCount; anchor++)
        {
            float bestScore = 0;
            int bestClass = -1;
            for (int classId = 0; classId < _labels.Length; classId++)
            {
                float score = values[(classId + 4) * _anchorCount + anchor];
                if (float.IsFinite(score) && score > bestScore)
                {
                    bestClass = classId;
                    bestScore = score;
                }
            }
            if (bestClass < 0 || bestScore < cutoff) continue;

            float centerX = values[anchor];
            float centerY = values[_anchorCount + anchor];
            float halfWidth = values[2 * _anchorCount + anchor] * 0.5f;
            float halfHeight = values[3 * _anchorCount + anchor] * 0.5f;
            if (!float.IsFinite(centerX) || !float.IsFinite(centerY) ||
                !float.IsFinite(halfWidth) || !float.IsFinite(halfHeight) || halfWidth <= 0 || halfHeight <= 0)
                continue;

            float left = Math.Clamp((centerX - halfWidth) * scaleX, 0, cropSize.Width);
            float top = Math.Clamp((centerY - halfHeight) * scaleY, 0, cropSize.Height);
            float right = Math.Clamp((centerX + halfWidth) * scaleX, 0, cropSize.Width);
            float bottom = Math.Clamp((centerY + halfHeight) * scaleY, 0, cropSize.Height);
            if (right <= left || bottom <= top) continue;

            var box = new CharacterBox(RectangleF.FromLTRB(left, top, right, bottom), bestScore, bestClass);
            var priority = (bestScore, string.IsNullOrWhiteSpace(_labels[bestClass]));
            if (_candidates.Count < MaxCandidates)
                _candidates.Enqueue(box, priority);
            else
                _candidates.EnqueueDequeue(box, priority);
        }
    }

    private static bool IsDuplicate(RectangleF bounds, List<CharacterBox> selected)
    {
        foreach (CharacterBox other in selected)
        {
            RectangleF intersection = RectangleF.Intersect(bounds, other.Bounds);
            float area = intersection.Width * intersection.Height;
            float union = bounds.Width * bounds.Height + other.Bounds.Width * other.Bounds.Height - area;
            if (area > NmsThreshold * union) return true;
        }
        return false;
    }

    private static string?[] LoadLabels(string catalogPath, int expectedCount)
    {
        string labelsPath = Path.ChangeExtension(catalogPath, ".labels.json");
        using FileStream file = File.OpenRead(labelsPath);
        var labels = JsonSerializer.Deserialize<string?[]>(file);
        if (labels?.Length != expectedCount)
            throw new InvalidDataException($"Satpa OCR requires {expectedCount} class-label entries.");
        return labels;
    }

    public void Dispose()
    {
        _sourcePlanes?.Dispose();
        _destinationPlanes?.Dispose();
        _bgr?.Dispose();
        _resized?.Dispose();
        foreach (Mat? plane in _planes) plane?.Dispose();
        foreach (Mat? plane in _floatPlanes) plane?.Dispose();
        _inputs?.Clear();
        _inputTensor?.Dispose();
        _runOptions?.Dispose();
        _session.Dispose();
    }

    internal readonly record struct CharacterBox(RectangleF Bounds, float Score, int ClassId)
    {
        public float CenterX => Bounds.Left + Bounds.Width * 0.5f;
    }
}

