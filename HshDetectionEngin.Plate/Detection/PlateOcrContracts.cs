using System.Drawing;
using Emgu.CV;

namespace HshDetectionEngin.Plate;

internal interface IPlateTextRecognizer : IDisposable
{
    double LastInferenceMs { get; }
    bool UsesLatinAlphabet => false;

    PlateOcrResult Read(Mat crop);
}

/// <summary>
/// The normalized result shared by every plate OCR decoder.
/// A decoder may provide character bounds when its model detects glyph boxes;
/// sequence and glyph-classification models can leave bounds null.
/// </summary>
internal sealed record PlateOcrCharacter(string Symbol, float Confidence, RectangleF? Bounds = null);

// Text retains the readable symbols even when the decoder rules out acceptance
// (for example, an unknown class survived alongside those symbols).
internal sealed record PlateOcrResult(
    string Text,
    float Confidence,
    IReadOnlyList<PlateOcrCharacter>? CharacterDetails = null,
    bool CanAcceptText = true)
{
    public IReadOnlyList<PlateOcrCharacter> Characters { get; } =
        CharacterDetails ?? Array.Empty<PlateOcrCharacter>();

    // Kept separate so ordinary recognition still sees exactly its configured score cutoff.
    internal PlateOcrResult? WeakEvidence { get; init; }
    internal bool EvidenceVeto { get; init; }
    internal bool IsSupplemented { get; init; }
    internal PlateOcrSupplementState SupplementState { get; init; }

    internal PlateOcrResult ForSupplement(bool usesLatinAlphabet) =>
        EvidenceVeto || IsComplete(usesLatinAlphabet) || WeakEvidence is not { EvidenceVeto: false } extra
            ? this : extra;

    internal bool IsComplete(bool usesLatinAlphabet)
    {
        if (EvidenceVeto || !CanAcceptText || !float.IsFinite(Confidence) || Characters.Count != Text.Length ||
            !PlateTextValidation.IsValid(Text, usesLatinAlphabet)) return false;
        for (int i = 0; i < Characters.Count; i++)
        {
            var glyph = Characters[i];
            if (glyph.Symbol.Length != 1 || glyph.Symbol[0] != Text[i] || !float.IsFinite(glyph.Confidence))
                return false;
        }
        return true;
    }

    internal PlateOcrResult? SingleFrameCandidate(float threshold, bool usesLatinAlphabet = false)
    {
        PlateOcrResult candidate = ForSupplement(usesLatinAlphabet);
        return float.IsFinite(threshold) && candidate.IsComplete(usesLatinAlphabet) && candidate.Confidence >= threshold
            ? candidate : null;
    }
}
