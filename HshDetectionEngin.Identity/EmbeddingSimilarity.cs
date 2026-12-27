namespace HshDetectionEngin.Identity;

internal static class EmbeddingSimilarity
{
    internal static float Cosine(IReadOnlyList<float> a, IReadOnlyList<float> b)
    {
        if (a.Count != b.Count || a.Count == 0) return 0;
        double dot = 0, aa = 0, bb = 0;
        for (int i = 0; i < a.Count; i++)
        {
            dot += a[i] * b[i];
            aa += a[i] * a[i];
            bb += b[i] * b[i];
        }
        return aa <= 0 || bb <= 0 ? 0 : (float)(dot / Math.Sqrt(aa * bb));
    }
}
