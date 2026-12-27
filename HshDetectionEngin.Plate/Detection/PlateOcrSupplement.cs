namespace HshDetectionEngin.Plate;

internal enum PlateOcrSupplementState { Unexamined, Pending, TooManyWeak, Ready }

/// <summary>Fresh observations from a single track, with no retained images.</summary>
internal sealed class PlateOcrSupplement
{
    private const int MaxObservations = 8;
    private const int MaxHypotheses = 48;
    private const int PersianLength = 8;
    private readonly Queue<(long Frame, PlateOcrCharacter[] Glyphs)> _observations = new(MaxObservations);
    private long _frame;
    private float _threshold;
    private bool _latin;

    public PlateOcrResult Observe(PlateOcrResult fresh, float threshold, bool usesLatinAlphabet = false)
    {
        var read = fresh.ForSupplement(usesLatinAlphabet);
        if (_threshold != threshold || _latin != usesLatinAlphabet)
        {
            _observations.Clear();
            _frame = 0;
            _threshold = threshold;
            _latin = usesLatinAlphabet;
        }
        bool followup = _frame++ > 0;
        while (_observations.TryPeek(out var oldest) && _frame - oldest.Frame >= MaxObservations)
            _observations.Dequeue();
        bool complete = read.IsComplete(usesLatinAlphabet);
        int weak = read.Characters.Count(ch => !float.IsFinite(ch.Confidence) || ch.Confidence < threshold);
        if (complete && weak == 0 && float.IsFinite(threshold))
            return read with { SupplementState = PlateOcrSupplementState.Ready, IsSupplemented = followup };
        if (complete && weak >= 3)
            return read with { CanAcceptText = false, SupplementState = PlateOcrSupplementState.TooManyWeak };

        var pending = read with { CanAcceptText = false, SupplementState = PlateOcrSupplementState.Pending };
        int length = usesLatinAlphabet ? read.Characters.Count : PersianLength;
        if (!float.IsFinite(threshold) || read.EvidenceVeto || weak == read.Characters.Count || read.Characters.Count > length ||
            length > PlateTextValidation.MaximumLatinLength || usesLatinAlphabet && !complete ||
            read.Characters.Any(ch => ch.Symbol.Length != 1 || !float.IsFinite(ch.Confidence)))
            return pending;

        // A weak guess can put a digit in the letter slot (or vice versa).
        // Keep the remaining strong, ordered glyphs as a partial observation.
        bool malformed = read.Characters.Count == length && !complete;
        if (malformed && (!read.CanAcceptText || weak is 0 or >= 3)) return pending;
        var current = malformed
            ? read.Characters.Where(ch => ch.Confidence >= threshold).ToArray()
            : read.Characters.ToArray();
        _observations.Enqueue((_frame, current));
        if (_observations.Count < 2) return pending;

        // A Latin identifier has no fixed slot layout. Corroborate an observed
        // full layout of the same length; never extrapolate a longer identifier.
        var observations = _observations.Select(observation => observation.Glyphs)
            .Where(row => !usesLatinAlphabet || row.Length == length)
            .OrderByDescending(row => row.Length).ToArray();
        if (observations.Length < 2) return pending;

        // Each hypothesis holds only above-threshold symbols. An empty slot
        // remains possible until another frame actually supplies its symbol.
        var hypotheses = new HashSet<string> { new string('\0', length) };
        var next = new HashSet<string>();
        foreach (var row in observations)
        {
            next.Clear();
            foreach (string hypothesis in hypotheses)
                foreach (int mask in Placements(length, row.Length))
                {
                    if (!TryPlace(hypothesis, row, mask, threshold, usesLatinAlphabet, out string merged))
                        continue;
                    next.Add(merged);
                    // Ambiguity is a reason to wait for a clearer read. Never choose
                    // the first few placements just because the work limit was met.
                    if (next.Count > MaxHypotheses) return pending;
                }
            if (next.Count == 0) return pending;
            (hypotheses, next) = (next, hypotheses);
        }
        if (hypotheses.Count != 1) return pending;
        string text = hypotheses.Single();
        if (text.Contains('\0') || !PlateTextValidation.IsValid(text, usesLatinAlphabet)) return pending;

        // Strong readings determine the symbols. Bounds are usable only when
        // their position and symbol also match the newest crop unambiguously.
        var glyphs = new PlateOcrCharacter?[length];
        foreach (var row in observations)
        {
            var placements = Placements(length, row.Length)
                .Where(mask => TryPlace(text, row, mask, threshold, usesLatinAlphabet, out _)).ToArray();
            if (placements.Length == 0) return pending;
            for (int i = 0; i < row.Length; i++)
            {
                int slot = Slot(placements[0], i);
                if (placements.Any(mask => Slot(mask, i) != slot) || text[slot] != row[i].Symbol[0])
                    continue;
                var previous = glyphs[slot];
                var bounds = ReferenceEquals(current, row) ? row[i].Bounds : previous?.Bounds;
                float confidence = Math.Max(previous?.Confidence ?? 0, row[i].Confidence);
                glyphs[slot] = new PlateOcrCharacter(row[i].Symbol, confidence, bounds);
            }
        }
        if (glyphs.Any(ch => ch == null || ch.Confidence < threshold)) return pending;
        var confirmed = glyphs.Select(ch => ch!).ToArray();
        return new PlateOcrResult(text, confirmed.Average(ch => ch.Confidence), confirmed)
        { IsSupplemented = true, SupplementState = PlateOcrSupplementState.Ready };
    }

    // Bits give the ordered plate slots occupied by an observation (e.g. a
    // seven-glyph Persian read has eight possible ways to omit one position).
    private static readonly int[][][] Masks = Enumerable.Range(0, PlateTextValidation.MaximumLatinLength + 1)
        .Select(length => Enumerable.Range(0, length + 1).Select(count =>
            Enumerable.Range(0, 1 << length)
                .Where(mask => System.Numerics.BitOperations.PopCount((uint)mask) == count).ToArray()).ToArray()).ToArray();

    private static int[] Placements(int length, int count) => Masks[length][count];

    private static bool TryPlace(string hypothesis, PlateOcrCharacter[] row, int mask, float threshold,
        bool latin, out string merged)
    {
        Span<char> slots = stackalloc char[hypothesis.Length];
        hypothesis.AsSpan().CopyTo(slots);
        merged = hypothesis;
        int index = 0;
        bool changed = false;
        for (int slot = 0; slot < slots.Length; slot++)
        {
            if ((mask & (1 << slot)) == 0) continue;
            var glyph = row[index++];
            char symbol = glyph.Symbol[0];
            bool needsDigit = slot != 2;
            if (!latin && char.IsDigit(symbol) != needsDigit) return false;
            if (glyph.Confidence < threshold) continue;
            if (slots[slot] != '\0' && slots[slot] != symbol) return false;
            if (slots[slot] == symbol) continue;
            slots[slot] = symbol;
            changed = true;
        }
        if (changed) merged = new string(slots);
        return true;
    }

    private static int Slot(int mask, int index)
    {
        for (int i = 0; i < index; i++) mask &= mask - 1;
        return System.Numerics.BitOperations.TrailingZeroCount((uint)mask);
    }
}
