using System.Drawing;
using Emgu.CV;
using Emgu.CV.CvEnum;
using HshDetectionEngin;
using HshDetectionEngin.Plate;

internal static class PlatePipelineDependencyChecks
{
    public static void Run(Action<bool, string> check)
    {
        using var frame = new Mat(72, 152, DepthType.Cv8U, 3);
        var context = new ProcessingContext
        {
            Image = frame,
            CameraId = "test",
            CameraName = "Test",
            Timestamp = DateTime.UnixEpoch,
            SourceBounds = new Rectangle(Point.Empty, frame.Size),
            OriginalFrameSize = frame.Size
        };
        var options = new PlateProcessingOptions
        {
            Confidence = .6f,
            NmsIoU = .4f,
            CharacterConfidence = .7f,
            CharacterRecognitionEnabled = true,
            SupplementaryOcr = false
        };
        var calls = new List<string>();
        var detector = new Detector(calls);
        var recognizer = new Recognizer(calls);

        IPlateDetector CreateDetector(PlateProcessingOptions settings, int threads)
        {
            check(ReferenceEquals(settings, options) && threads == 2, "Detector creation must receive the configured settings and thread count.");
            calls.Add("create detector");
            return detector;
        }

        IPlateTextRecognizer CreateRecognizer(PlateProcessingOptions settings, int threads)
        {
            check(ReferenceEquals(settings, options) && threads == 2, "OCR creation must receive the configured settings and thread count.");
            calls.Add("create OCR");
            return recognizer;
        }

        using (var pipeline = new PlatePipeline(options, 10, 2, false, CreateDetector, CreateRecognizer))
        using (var result = pipeline.Process(context))
        {
            var plate = result.Detections.Single();
            var metadata = plate.Metadata!;
            check(detector.Thresholds == (.6f, .4f, .7f), "Frame processing must pass all three thresholds to the detector.");
            check(plate.Kind == AnalysisKind.Plate && plate.Label == "AX12" && metadata["Accepted"] is true &&
                metadata["RecognitionSource"] is "Ocr", "A valid OCR read at the configured threshold must be accepted.");
            check(plate.Bounds == new Rectangle(16, 7, 88, 36) && recognizer.CropSize == plate.Bounds.Size,
                "The recognizer must receive the expanded crop for the detected plate.");
            check(pipeline.LastInferenceMs == 5, "The pipeline must combine detector and OCR timings.");
        }
        check(calls.SequenceEqual(["create detector", "create OCR", "thresholds", "detect", "read", "dispose OCR", "dispose detector"]),
            "The pipeline must create and use each stage once, then release them in reverse order.");

        foreach (bool trackOnly in new[] { true, false })
        {
            calls.Clear();
            detector = new Detector(calls);
            options.CharacterRecognitionEnabled = trackOnly;
            using (var pipeline = new PlatePipeline(options, 10, 2, trackOnly, CreateDetector, CreateRecognizer))
            using (var result = pipeline.Process(context))
            {
                var plate = result.Detections.Single();
                float? expectedCharacter = trackOnly ? null : options.CharacterConfidence;
                check(detector.Thresholds.Character == expectedCharacter,
                    "Only tracking mode should disable the detector's character threshold.");
                check((plate.Metadata!.GetValueOrDefault("TrackPending") is true) == trackOnly,
                    "Only a tracked detection should request completion.");
            }
            check(calls.SequenceEqual(["create detector", "thresholds", "detect", "dispose detector"]),
                "Tracking and detector-only processing must skip OCR creation, reads and disposal.");
        }
    }

    private sealed class Detector(List<string> calls) : IPlateDetector
    {
        public double LastInferenceMs => 2;
        public bool HasCharacterClasses => false;
        public (float Confidence, float Nms, float? Character) Thresholds { get; private set; }

        public void UpdateThresholds(float confidence, float nmsIou, float? characterConfidence = null)
        {
            calls.Add("thresholds");
            Thresholds = (confidence, nmsIou, characterConfidence);
        }

        public List<PlateDetection> Detect(Mat bgrFrame)
        {
            calls.Add("detect");
            return [new PlateDetection(20, 10, 80, 30, PersianPlate.PlateClassId, "plate", .9f)];
        }

        public void Dispose() => calls.Add("dispose detector");
    }

    private sealed class Recognizer(List<string> calls) : IPlateTextRecognizer
    {
        public double LastInferenceMs => 3;
        public bool UsesLatinAlphabet => true;
        public Size CropSize { get; private set; }

        public PlateOcrResult Read(Mat crop)
        {
            calls.Add("read");
            CropSize = crop.Size;
            return new PlateOcrResult("AX12", .7f, [new("A", .7f), new("X", .7f), new("1", .7f), new("2", .7f)]);
        }

        public void Dispose() => calls.Add("dispose OCR");
    }
}
