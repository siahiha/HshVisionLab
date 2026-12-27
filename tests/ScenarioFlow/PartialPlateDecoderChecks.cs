using System.Drawing;
using HshDetectionEngin.Plate;
using SatpaBox = HshDetectionEngin.Plate.SatpaYoloPlateRecognizer.CharacterBox;

static class PartialPlateDecoderChecks
{
    public static void Run(Action<bool, string> check)
    {
        CheckLabelSidecars(check);
        PlateOcrSupplementChecks.Run(check);
        string?[] satpaLabels = ["۱", "۲", "ب", null];
        string[] yoloLabels = ["1", "2", "Be"];
        int[] plate = [0, 1, 2, 1, 0, 1, 0, 1];
        const string expected = "۱۲ب۲۱۲۱۲";

        SatpaBox Box(int position, int classId, float score) =>
            new(new RectangleF(position * 12, 1, 8, 10), score, classId);
        PlateOcrResult Satpa(params SatpaBox[] boxes) => SatpaYoloPlateRecognizer.SelectCharacters(
            boxes.OrderByDescending(box => box.Score).ToArray(), [], satpaLabels, false);
        PlateOcrResult Yolo(params SatpaBox[] boxes)
        {
            float[] rows = boxes.SelectMany(box => new float[] { box.Bounds.Left, box.Bounds.Top,
                box.Bounds.Right, box.Bounds.Bottom, box.Score, box.ClassId }).ToArray();
            return Yolo26PlateRecognizer.Decode(rows, new Size(160, 20), yoloLabels, .5f, 1, 0, 0);
        }

        var known = plate.Select((classId, i) => Box(i, classId, .71f + i * .03f)).ToArray();
        foreach (var (name, decode) in new (string, Func<SatpaBox[], PlateOcrResult>)[]
                 { ("Satpa", Satpa), ("YOLO26", Yolo) })
        {
            for (int length = 1; length <= known.Length; length++)
            {
                var boxes = known.Take(length).ToArray();
                var reading = decode(boxes.Reverse().ToArray());
                check(reading.CanAcceptText == (length == 8) &&
                    reading.Text == expected[..length] && reading.Characters.Count == length &&
                    reading.Characters.Select(ch => ch.Bounds).SequenceEqual(boxes.Select(box => (RectangleF?)box.Bounds)) &&
                    reading.Characters.Select(ch => ch.Confidence).SequenceEqual(boxes.Select(box => box.Score)) &&
                    Math.Abs(reading.Confidence - boxes.Average(box => box.Score)) < .00001f,
                    $"{name} must preserve {length} readable glyphs in plate order, with their original scores and boxes");
            }
            var empty = decode([]);
            check(empty.Text == "" && empty.Characters.Count == 0 && empty.Confidence == 0,
                $"{name} must keep a crop without readable glyphs empty");
            var extra = decode([.. known, Box(8, 0, .51f)]);
            check(extra.Text == expected && extra.Characters.Count == 8,
                $"{name} must still select the eight strongest Persian glyphs for a full read");
        }

        var vetoed = Satpa([.. known, Box(8, 3, .99f)]);
        check(!vetoed.CanAcceptText && vetoed.Text == expected &&
            string.Concat(vetoed.Characters.Select(ch => ch.Symbol)) == expected &&
            Math.Abs(vetoed.Confidence - known.Average(box => box.Score)) < .00001f,
            "A distinct unknown Satpa glyph must veto even a valid-looking plate while retaining its known glyphs");
        var suppressed = Satpa([.. known, Box(0, 3, .60f)]);
        check(suppressed.CanAcceptText && suppressed.Text == expected,
            "An unknown Satpa candidate suppressed by a stronger known glyph must not veto a full read");
        var joinedLabels = new[] { "۱۲", "ب", "۱" };
        var sevenBoxes = new[] { 0, 1, 2, 2, 2, 2, 2 }.Select((id, i) => Box(i, id, .90f)).ToArray();
        var joined = SatpaYoloPlateRecognizer.SelectCharacters(sevenBoxes, [], joinedLabels, false);
        check(!joined.CanAcceptText && PlateTextValidation.IsValid(joined.Text, false) && joined.Characters.Count == 7,
            "A multi-character class in a custom Persian catalog must not qualify a seven-box read as a full plate");
        check(Satpa(Box(0, 3, .95f)) is { Text.Length: 0, Characters.Count: 0, Confidence: 0 },
            "A crop containing only an unknown Satpa glyph must stay unread");
        var latinBoxes = known.Append(Box(8, 2, .70f)).OrderByDescending(box => box.Score).ToArray();
        var latin = SatpaYoloPlateRecognizer.SelectCharacters(latinBoxes, [], ["1", "2", "B"], true);
        check(latin.Text == "12B21212B" && latin.Characters.Count == 9,
            "Latin Satpa reads must keep their original variable length");
        check(Yolo(Box(0, 15, .95f), Box(1, 0, .20f)) is { Text.Length: 0, Characters.Count: 0, Confidence: 0 },
            "Out-of-range and below-threshold YOLO26 candidates must not become readable glyphs");
        List<PlateDetection> detectorGlyphs = [new(20, 1, 8, 10, 0, "0", .9f), new(1, 1, 8, 10, 1, "تشریفات", .9f)];
        check(PlatePipeline.BuildPlateText(detectorGlyphs) == "تشریفات۰" && detectorGlyphs[0].X == 1,
            "Detector-only evidence must retain each label intact and list its boxes in reading order");

        string? Reject(PlateOcrResult read, bool latinAlphabet = false) => PlateTextValidation.GetTextRejectionReason(
            read.Text, read.Characters.Count, latinAlphabet, read.CanAcceptText);
        check(Reject(vetoed) == "IncompleteText" && Reject(joined) == "IncompleteText" &&
            Reject(Satpa(known[..7])) == "IncompleteText" && Reject(Satpa()) == "IncompleteText",
            "An unreadable, short or unknown-glyph Persian read must qualify as missing characters");
        var allDigits = known.Select(box => box with { ClassId = 0 }).ToArray();
        check(Reject(Satpa(allDigits)) == "InvalidTextFormat" && Reject(suppressed) is null,
            "Eight confident known glyphs must distinguish a malformed Persian plate from a valid one");
        check(PlateTextValidation.GetTextRejectionReason("ABC", 3, true, true) == "IncompleteText" &&
            PlateTextValidation.GetTextRejectionReason("ABCD", 4, true, true) == "InvalidTextFormat" &&
            PlateTextValidation.GetTextRejectionReason("ABC1", 4, true, false) == "IncompleteText" &&
            PlateTextValidation.GetTextRejectionReason("ABC1", 4, true, true) is null && Reject(latin, true) is null,
            "Latin reads use the four-glyph minimum and still honor an unknown-class veto");
    }

    private static void CheckLabelSidecars(Action<bool, string> check)
    {
        using var data = new TestDataDirectory();
        string model = Path.Combine(data.Root, "sample.onnx");
        string sidecar = Path.Combine(data.Root, "sample.labels.json");
        string[] fallback = ["0", "ب"];
        string[] alternate = ["0", "ث", "ج"];

        check(ReferenceEquals(PlateOcrLabels.LoadOrDefault(model, fallback), fallback) &&
            ReferenceEquals(PlateOcrLabels.LoadOrDefault(model, alternate), alternate),
            "A missing label file must retain each recognizer's own fallback array");

        File.WriteAllText(sidecar, """["۲","ب","۱","ب"]""");
        check(PlateOcrLabels.LoadOrDefault(model, fallback).SequenceEqual(["۲", "ب", "۱", "ب"]),
            "A valid label file must preserve class order and repeated symbols");

        foreach (string content in new[] { "[]", "null", "", "[broken" })
        {
            File.WriteAllText(sidecar, content);
            check(ReferenceEquals(PlateOcrLabels.LoadOrDefault(model, fallback), fallback),
                "Empty, null or malformed labels must return the original fallback array");
        }
    }
}
