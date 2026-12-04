using System.Drawing;
using Emgu.CV;
using Emgu.CV.CvEnum;
using HshDetectionEngin;

internal static class SupplementaryInlineChecks
{
    public static void Run(Action<bool, string> check)
    {
        using var buffer = new InlinePlateReadBuffer();
        using var image = new Mat(16, 20, DepthType.Cv8U, 3);
        var observed = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var key = Guid.NewGuid();
        var results = new List<(bool Accepted, long Sequence, DateTime At)>();
        AnalysisDetection Read(Guid id, bool pending, bool first, bool lone, bool fresh = true) =>
            new(AnalysisKind.Plate, "Plate", .95f, new Rectangle(2, 1, 15, 10), 1,
                new Dictionary<string, object?> { ["Accepted"] = !pending, ["PlateReadAttempted"] = fresh })
                { PlateFollowUp = new(id, pending, first, lone) };
        void Publish(AnalysisDetection d, Mat source, DateTime at, long sequence)
        {
            check(source.Size == image.Size, "Delayed decision must retain original source geometry.");
            results.Add((d.Metadata!["Accepted"] is true, sequence, at));
        }
        bool Offer(AnalysisDetection d, long seq) => buffer.CanPublish(d, image, observed, seq, 0);
        check(!Offer(Read(key, true, true, true), 10), "One weak average-qualified read must wait.");
        check(!Offer(Read(key, true, true, true, false), 11), "Cached OCR cannot become a fresh read.");
        buffer.Flush(100, Publish);
        check(results.Count == 0, "A pending result must not escape early.");
        buffer.Flush(long.MaxValue, Publish);
        check(results.Single() == (true, 10, observed), "A lone average-qualified read must retain its time and sequence.");
        results.Clear();
        Offer(Read(key, true, true, true), 20);
        Offer(Read(key, true, false, false), 21);
        buffer.Flush(long.MaxValue, Publish);
        check(results.Single().Accepted == false, "Later unresolved reads cannot use the lone-frame fallback.");
        results.Clear();
        Offer(Read(key, true, true, false), 30);
        var other = Guid.NewGuid();
        Offer(Read(other, true, true, false), 30);
        check(Offer(Read(key, false, false, false), 31), "A completed read must publish immediately.");
        var afterCompletion = Read(key, true, false, false) with { PlateFollowUp = new(key, true, false, false, true) };
        check(!Offer(afterCompletion, 32), "A later incomplete read cannot reopen a recognized track as unknown.");
        buffer.Flush(long.MaxValue, Publish);
        check(results.Count == 1 && !results[0].Accepted, "Only the other incomplete track should expire as unknown.");
    }
}
