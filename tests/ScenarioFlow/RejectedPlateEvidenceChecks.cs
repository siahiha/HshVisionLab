using System.Drawing;
using System.Reflection;
using Emgu.CV;
using Emgu.CV.CvEnum;
using HshDetectionEngin;
using HshDetectionEngin.Plate;

static class RejectedPlateEvidenceChecks
{
    public static void Run(Action<bool, string> check)
    {
        PartialPlateDecoderChecks.Run(check);
        var pipeline = typeof(PlateOcrModelDescriptor).Assembly.GetType("HshDetectionEngin.Plate.PlatePipeline")!;
        var evidenceScore = pipeline.GetMethod("EvidenceConfidence", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            object?[] args = [invalid, true];
            var safe = (float)evidenceScore.Invoke(null, args)!;
            args[0] = 0.75f;
            var finite = (float)evidenceScore.Invoke(null, args)!;
            check(safe == 0f && finite == 0.75f && args[1] is false,
                "Unrepresentable OCR scores must keep the reading rejected while preserving subsequent finite glyph scores");
        }
        var characterBounds = pipeline.GetMethod("CharacterBounds", BindingFlags.Static | BindingFlags.NonPublic)!;
        check(characterBounds.Invoke(null, [1f, 2f, float.NaN, 5f]) is null &&
            characterBounds.Invoke(null, [1f, 2f, 3f, 5f]) is Dictionary<string, object?> { Count: 4 },
            "Missing glyph coordinates must be omitted without changing finite character bounds");
        using var camera = new CameraRuntime(new CameraSettings { Enabled = false });
        using var source = new Mat(16, 32, DepthType.Cv8U, 3);
        var observed = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
        var publish = typeof(CameraRuntime).GetMethod("PublishRejectedPlateResults", BindingFlags.NonPublic | BindingFlags.Instance)!;
        AnalysisDetection Sample(string reason, bool attempted = true, bool accepted = false) => new(
            AnalysisKind.Plate, "Plate", 0.9f, new Rectangle(2, 1, 10, 6), 7,
            new Dictionary<string, object?> { ["Accepted"] = accepted, ["RejectionReason"] = reason, ["PlateReadAttempted"] = attempted,
                ["PlateText"] = "", ["Threshold"] = 0.9f });

        var rejected = new[] { Sample("IncompleteText"), Sample("LowRecognitionConfidence") };
        AnalysisDetection[] excluded =
        [
            Sample("LowDetectionConfidence"), Sample("IncompleteText", attempted: false),
            Sample("InvalidTextFormat"), Sample("RecognitionFailed"), Sample("IncompleteText", accepted: true),
            Sample("IncompleteText") with { Kind = AnalysisKind.Face }, Sample("IncompleteText") with { Confidence = .89f },
            Sample("LowRecognitionConfidence") with { Confidence = float.PositiveInfinity }
        ];
        int batches = 0;
        camera.RejectedPlateResultsReady += (sender, items, frame, time, sequence) =>
        {
            batches++;
            check(ReferenceEquals(sender, camera) && ReferenceEquals(frame, source) && time == observed && sequence == 81,
                "Rejected plate evidence must deliver the original frame and its receive stamp");
            check(items.SequenceEqual(rejected), "Only fresh plate reads rejected after box detection must enter the rejected history");
        };
        publish.Invoke(camera, [rejected.Concat(excluded).ToArray(), source, observed, 81L]);
        publish.Invoke(camera, [excluded, source, observed, 82L]);
        check(batches == 1, "An accepted, cached, unattempted or low-confidence box must not produce a rejected history batch");
    }
}
