using System.Drawing;
using System.Reflection;
using System.Text.Json.Nodes;
using HshDetectionEngin;
using HshDetectionService;

internal static class DetectionComponentChecks
{
    public static void Run(Action<bool, string> check)
    {
        var build = typeof(DetectionRuntimeHost).GetMethod("BuildDetectionComponent",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        JsonObject Project(AnalysisKind kind, string label, Dictionary<string, object?> metadata)
        {
            var detection = new AnalysisDetection(kind, label, .9f, new Rectangle(8, 4, 16, 8), 7, metadata);
            return (JsonObject)build.Invoke(null, [detection, new Size(32, 16)])!;
        }

        var identity = new Dictionary<string, object?>
        {
            ["IdentityId"] = "synthetic-person", ["Recognized"] = true, ["IsUnknown"] = true,
            ["Similarity"] = .85f, ["FaceRecordConfidence"] = .65f, ["PalmRecognitionThreshold"] = .75f,
            ["MatchedSampleId"] = "synthetic-sample", ["PersonNumber"] = 42
        };
        var face = Project(AnalysisKind.Face, "Sample", identity);
        var palm = Project(AnalysisKind.Palm, "Sample", identity);
        string[] identityKeys = ["componentId", "kind", "status", "label", "confidence", "threshold",
            "trackId", "bounds", "repeatIdentity", "recognitionStatus", "recognition"];
        foreach (var item in new[] { face, palm })
        {
            check(item.Select(pair => pair.Key).SequenceEqual(identityKeys) &&
                item["bounds"]!["xNormalized"]!.GetValue<float>() == .25f &&
                item["recognitionStatus"]!.GetValue<string>() == "Matched" &&
                item["recognition"]!["personId"]!.GetValue<string>() == "synthetic-person",
                "Matched components retain the identity fields and normalized bounds");
        }
        check(face["recognition"]!["isUnknown"]!.GetValue<bool>() &&
            !palm["recognition"]!["isUnknown"]!.GetValue<bool>() &&
            face["recognition"]!["minimumSimilarity"]!.GetValue<float>() == .65f &&
            palm["recognition"]!["minimumSimilarity"]!.GetValue<float>() == .75f,
            "Only faces honor the explicit unknown flag and each kind has its own similarity threshold");

        var unknown = Project(AnalysisKind.Face, "Unknown sample", identity);
        var fields = unknown["recognition"]!.AsObject();
        check(unknown["recognitionStatus"]!.GetValue<string>() == "Unknown" &&
            fields["personNumber"]!.GetValue<int>() == 0 &&
            new[] { "personId", "name", "similarity", "matchedSampleId" }
                .All(key => fields.ContainsKey(key) && fields[key] is null),
            "Unknown faces retain explicit null identity fields");

        var rejected = Project(AnalysisKind.Plate, "Sample", new()
        {
            ["Accepted"] = false, ["RejectionReason"] = "IncompleteText", ["OverlayThreshold"] = .5f
        });
        check(rejected["status"]!.GetValue<string>() == "Rejected" &&
            rejected["rejectionReason"]!.GetValue<string>() == "IncompleteText" &&
            rejected["plateText"]!.GetValue<string>() == "" && rejected["characters"] is JsonArray { Count: 0 },
            "Explicit rejection takes precedence over confidence and suppresses fallback plate text");

        var latin = Project(AnalysisKind.Plate, "Sample", new()
        {
            ["Accepted"] = true, ["PlateAlphabet"] = "latin_plate", ["VehicleColor"] = "blue"
        });
        check(latin["plateAlphabet"]!.GetValue<string>() == "latin_plate" &&
            !latin["isValidIranianPlate"]!.GetValue<bool>() && !latin.ContainsKey("rejectionReason") &&
            latin["vehicleColor"]!["color"]!.GetValue<string>() == "blue",
            "Accepted Latin plates retain alphabet and vehicle color without an Iranian validity flag set");
    }
}
