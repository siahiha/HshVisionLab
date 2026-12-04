using System.Drawing;
using HshDetectionEngin.Plate;
using SatpaBox = HshDetectionEngin.Plate.SatpaYoloPlateRecognizer.CharacterBox;

static class PlateOcrSupplementChecks
{
    public static void Run(Action<bool, string> check)
    {
        const string text = "۱۲ب۳۴۵۶۷";
        static PlateOcrResult Read(string value, params int[] weak)
        {
            var glyphs = value.Select((symbol, i) => new PlateOcrCharacter(symbol.ToString(),
                weak.Contains(i) ? .56f : .91f, new RectangleF(i * 12, 0, 8, 12))).ToArray();
            return new PlateOcrResult(value, glyphs.Average(ch => ch.Confidence), glyphs, glyphs.Length == 8);
        }

        var read = Read(text, 0, 1);
        check(new PlateOcrSupplement().Observe(read, .55f).SupplementState == PlateOcrSupplementState.Ready &&
              new PlateOcrSupplement().Observe(read, .60f).SupplementState == PlateOcrSupplementState.Pending &&
              read.SingleFrameCandidate(.60f) == read && read.SingleFrameCandidate(.90f) == null,
            "The same evidence must follow the configured cutoff per slot or per mean in single-frame mode");
        var track = new PlateOcrSupplement();
        track.Observe(read, .60f);
        check(track.Observe(read, .60f).SupplementState == PlateOcrSupplementState.Pending,
            "Repeating a weak glyph cannot make it strong");
        var confirmed = track.Observe(Read(text, 6), .60f);
        check(confirmed.IsSupplemented && confirmed.CanAcceptText && confirmed.Text == text &&
            confirmed.Characters.All(ch => ch.Confidence >= .60f), "Complementary strong scores confirm the full plate");
        var ambiguous = new PlateOcrSupplement();
        ambiguous.Observe(Read("۱۲ب۳۴۵۶"), .60f);
        check(ambiguous.Observe(Read("۱۲ب۳۴۵۶"), .60f).SupplementState == PlateOcrSupplementState.Pending,
            "Repeating an identical partial cannot silently duplicate a slot");
        var partials = new PlateOcrSupplement();
        partials.Observe(Read(text[..7]), .60f);
        var completed = partials.Observe(Read(text[1..]), .60f);
        check(completed.IsSupplemented && completed.Text == text && completed.Characters[0].Bounds == null &&
              completed.Characters[1].Bounds?.X == 0,
            "Uniquely aligned partials can complete a plate without copying bounds from an older crop");
        var malformedTrack = new PlateOcrSupplement();
        var malformed = Read("۱۲۱۳۴۵۶۷", 2);
        check(malformed.SingleFrameCandidate(.60f) == null && !malformedTrack.Observe(malformed, .60f).CanAcceptText &&
              malformedTrack.Observe(Read(text[1..]), .60f).Text == text,
            "A weak guess in the letter slot must not hide the other seven strong glyphs from later frames");
        var conflicting = new PlateOcrSupplement();
        conflicting.Observe(Read(text, 0), .60f);
        check(!conflicting.Observe(Read("۱۲ب۳۴۵۶۸", 1), .60f).CanAcceptText,
            "Conflicting strong glyphs must not be resolved by arbitrary selection");
        var tooWeak = Read(text, 0, 1, 2);
        check(new PlateOcrSupplement().Observe(tooWeak, .60f).SupplementState == PlateOcrSupplementState.TooManyWeak &&
              tooWeak.SingleFrameCandidate(.60f) != null,
            "Three weak positions reject a multi-frame decision but keep the one-frame mean rule");
        var veto = read with { EvidenceVeto = true };
        var vetoTrack = new PlateOcrSupplement();
        vetoTrack.Observe(veto, .60f);
        check(veto.SingleFrameCandidate(.60f) == null && !vetoTrack.Observe(Read(text, 6), .60f).CanAcceptText,
            "Vetoed evidence must never supply strengths or qualify as a single-frame result");
        var aged = new PlateOcrSupplement();
        aged.Observe(Read(text[..7]), .60f);
        for (int i = 0; i < 8; i++) aged.Observe(new PlateOcrResult("", 0), .60f);
        check(!aged.Observe(Read(text[1..]), .60f).CanAcceptText,
            "An old sample cannot survive an unlimited run of empty observations");

        string[] labels = ["1", "2", "Be", "3", "4", "5", "6", "7"];
        var boxes = Enumerable.Range(0, 8)
            .Select(i => new SatpaBox(new RectangleF(12 * i, 0, 8, 12), i == 7 ? .56f : .91f, i)).ToArray();
        var rows = boxes.SelectMany(b => new[] { b.Bounds.Left, b.Bounds.Top, b.Bounds.Right, b.Bounds.Bottom,
            b.Score, (float)b.ClassId }).ToArray();
        foreach (var decode in new Func<bool, PlateOcrResult>[]
        {
            enabled => SatpaYoloPlateRecognizer.ReadRanked(boxes, [], text.Select(c => c.ToString()).ToArray(),
                false, .6f, enabled),
            enabled => Yolo26PlateRecognizer.Decode(rows, new Size(128, 24), labels, .6f, 1, 0, 0, enabled)
        })
        {
            var legacy = decode(false);
            var supplementary = decode(true);
            check(legacy.Text == text[..7] && legacy.WeakEvidence == null &&
                  supplementary.Text == legacy.Text && !supplementary.CanAcceptText &&
                  supplementary.SingleFrameCandidate(.6f)?.Text == text &&
                  new PlateOcrSupplement().Observe(supplementary, .6f).SupplementState == PlateOcrSupplementState.Pending,
                "Only opt-in decoding can expose subthreshold candidates and cannot silently accept them");
        }
    }
}
