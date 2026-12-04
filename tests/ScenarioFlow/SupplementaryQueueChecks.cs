using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using HshDetectionEngin;
using HshDetectionEngin.Plate;

internal static class SupplementaryQueueChecks
{
    private sealed class Recognizer : IRecognitionProcessor
    {
        public int Reads;
        public AnalysisDetection? Complete(Mat crop, AnalysisDetection detection) =>
            throw new InvalidOperationException("The legacy reader must not run for a pending supplementary read.");
        public ITrackRecognitionSession CreateTrackSession() => new Session(this);
        public void Dispose() { }
    }

    private sealed class Session(Recognizer recognizer) : ITrackRecognitionSession
    {
        private int _frames;
        public TrackRecognitionRead Read(Mat crop, AnalysisDetection detection)
        {
            Interlocked.Increment(ref recognizer.Reads);
            _frames++;
            var accepted = detection with { Label = "Resolved", Metadata = new Dictionary<string, object?> { ["Accepted"] = true } };
            var rejected = detection with { Label = "Unknown", Metadata = new Dictionary<string, object?> { ["Accepted"] = false } };
            if (detection.Label == "Confirm" && _frames == 2) return new(accepted);
            if (detection.Label == "TooWeak") return new(rejected);
            return new(rejected, true, detection.Label == "Weak" ? accepted : null);
        }
    }

    private sealed record Published(int? Track, bool Accepted, DateTime ObservedAt, long Sequence, byte Pixel, string SampleId);

    private sealed class Decoder : IPlateTextRecognizer
    {
        public PlateOcrResult Result = new("", 0);
        public PlateOcrResult Read(Mat crop) => Result;
        public double LastInferenceMs => 0;
        public void Dispose() { }
    }

    private static void CheckSingleFrameDecision(Action<bool, string> check)
    {
        var decoder = new Decoder();
        using var recognizer = new PlateCompletionRecognizer(new RecognitionDefinition { SupplementaryOcr = true, Confidence = .7f }, decoder);
        using var crop = new Mat();
        var detection = new AnalysisDetection(AnalysisKind.Plate, "Tracking", .95f, new Rectangle(2, 2, 8, 8), 1);
        const string text = "۱۲ب۳۴۵۶۷";
        PlateOcrResult Reading(float strong, float weak)
        {
            var glyphs = text.Select((c, i) => new PlateOcrCharacter(c.ToString(), i < 3 ? weak : strong)).ToArray();
            return new PlateOcrResult(text, glyphs.Average(g => g.Confidence), glyphs);
        }
        var session = recognizer.CreateTrackSession()!;
        decoder.Result = Reading(.95f, .52f);
        var first = session.Read(crop, detection);
        check(first.AwaitNextFrame && first.Result.Metadata!["Accepted"] is false && first.SingleFrameFallback?.Label == text,
            "A first complete read with three weak glyphs and adequate mean may qualify only if no second sample appears");
        var repeated = session.Read(crop, detection);
        check(!repeated.AwaitNextFrame && repeated.SingleFrameFallback is null && repeated.Result.Metadata!["Accepted"] is false,
            "A second complete read with three weak glyphs must be rejected even when its mean passes");
        session = recognizer.CreateTrackSession()!;
        session.Read(crop, detection);
        decoder.Result = Reading(.89f, .88f);
        check(session.Read(crop, detection).Result.Metadata!["Accepted"] is true,
            "An independently strong fresh reading can resolve a track after a three-weak sample");
        decoder.Result = Reading(.71f, .3f);
        var belowMean = recognizer.CreateTrackSession()!.Read(crop, detection);
        check(!belowMean.AwaitNextFrame && belowMean.SingleFrameFallback is null && belowMean.Result.Metadata!["Accepted"] is false,
            "A complete sample with three weak glyphs and inadequate mean has no single-frame exception");
    }

    public static void Run(Action<bool, string> check)
    {
        CheckSingleFrameDecision(check);
        var recognizer = new Recognizer();
        var registry = new ProcessingRegistry();
        registry.Register(new ProcessingModuleRegistration(ProcessingType.Plate, "Plate", AnalysisKind.Plate,
            (_, _) => [], recognizerFactory: _ => recognizer));
        var camera = new CameraSettings
        {
            RecognitionDefinitions = [new() { Id = "ocr", Kind = AnalysisKind.Plate }],
            Rois = [new() { Processing = [new() { ExecutionMode = "TrackAndQueue", RecognitionDefinitionId = "ocr" }] }]
        };
        var settings = camera.TrackingCompletion.SampleTypes.Single(s => s.Kind == AnalysisKind.Plate);
        settings.MaxSampleAgeMs = 1200;
        settings.MinEnqueueIntervalMs = 0;
        settings.RetryDelayMs = 0;
        settings.MaxAttemptsPerTrack = 2;
        using var published = new BlockingCollection<Published>();
        var errors = new ConcurrentQueue<string>();
        Action<Mat, AnalysisDetection, DateTime, long> publish = (frame, detection, timestamp, sequence) =>
            published.Add(new(detection.TrackId, detection.Metadata!["Accepted"] is true, timestamp,
                sequence, Marshal.ReadByte(frame.DataPointer), (string)detection.Metadata["SampleId"]!));
        var type = typeof(CameraRuntime).Assembly.GetType("HshDetectionEngin.TrackingCompletionWorker", true)!;
        using var worker = (IDisposable)Activator.CreateInstance(type, camera, registry, publish, (Action<string>)errors.Enqueue)!;
        var offer = type.GetMethod("Offer")!;
        SampleBufferStatus Status() => ((IReadOnlyList<SampleBufferStatus>)type.GetProperty("Status")!.GetValue(worker)!)
            .Single(s => s.Kind == AnalysisKind.Plate);
        void Submit(long sequence, byte pixel, DateTime timestamp, params (int Track, string Label)[] readings)
        {
            using var frame = new Mat(16, 16, DepthType.Cv8U, 1);
            frame.SetTo(new MCvScalar(pixel));
            var detections = readings.Select(r => new AnalysisDetection(AnalysisKind.Plate, r.Label, 1,
                new Rectangle(2, 2, 8, 8), r.Track, new Dictionary<string, object?> { ["RecognitionDefinitionId"] = "ocr" })).ToArray();
            offer.Invoke(worker, [frame, detections, timestamp, sequence, null]);
        }
        DateTime first = DateTime.UtcNow;
        Submit(1, 21, first, (1, "Weak"), (2, "Weak"), (3, "Partial"), (4, "Partial"), (5, "TooWeak"));
        check(SpinWait.SpinUntil(() => Status() is { InFlight: 0, Pending: 4, Completed: 1 }, 3000),
            "The first four ambiguous samples must await fresh frames; a terminal rejection publishes immediately");
        check(Status().MemoryBytes > 0, "Held input must remain accounted against the queue memory budget");
        Submit(1, 21, first, (1, "Weak"));
        DateTime second = DateTime.UtcNow;
        Submit(2, 62, second, (2, "Weak"), (3, "Confirm"));
        var results = new Dictionary<int, Published>();
        for (int i = 0; i < 5; i++)
        {
            check(published.TryTake(out var sample, 3500), "Pending OCR must finish at the sample deadline even when capture goes quiet");
            results.Add(sample!.Track!.Value, sample);
        }
        check(results[1] is { Accepted: true, Sequence: 1, Pixel: 21 } && results[1].ObservedAt == first,
            "A lone weak read must use its original average and owned source frame");
        check(results[2] is { Accepted: false, Sequence: 2, Pixel: 62 } && results[2].ObservedAt == second,
            "Two unresolved fresh reads must not fall back to an earlier mean");
        check(results[3] is { Accepted: true, Sequence: 2, Pixel: 62 } && results[3].ObservedAt == second,
            "Completed partial evidence must be associated with the confirming frame");
        check(!results[4].Accepted && !results[5].Accepted && results.Values.Select(r => r.SampleId).Distinct().Count() == 5,
            "One partial stays unknown, and different tracks must not share sample identity or evidence");
        check(SpinWait.SpinUntil(() => Status().MemoryBytes == 0, 1000) && recognizer.Reads == 7 && errors.IsEmpty,
            "Settling and duplicate sequences must not rerun inference; all source images must be released");
        Submit(3, 73, DateTime.UtcNow, (6, "Weak"));
        check(SpinWait.SpinUntil(() => recognizer.Reads == 8 && Status() is { Pending: 1, InFlight: 0 }, 1000),
            "Invalidation test requires an awaiting track");
        type.GetMethod("Invalidate")!.Invoke(worker, null);
        check(Status().MemoryBytes == 0 && Status().Pending == 0, "Invalidation must dispose held frames and clear evidence");
    }
}
