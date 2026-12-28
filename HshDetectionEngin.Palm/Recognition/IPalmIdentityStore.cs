namespace HshDetectionEngin.Palm;

/// <summary>Identity operations borrowed by palm processing. The caller owns the store.</summary>
internal interface IPalmIdentityStore
{
    PalmMatch? IdentifyKnown(IReadOnlyList<float> embedding, float minimumSimilarity);

    PalmMatch IdentifyOrCreateUnknown(
        IReadOnlyList<float> embedding,
        float minimumSimilarity,
        float unknownSimilarity,
        byte[]? palmImage,
        string originalFileName,
        float detectionConfidence);

    PalmMatch RegisterUnknownObservation(
        byte[] palmImage,
        string originalFileName,
        float detectionConfidence,
        string? personId = null);

    PalmSample RegisterSample(
        string name,
        IReadOnlyList<float> embedding,
        byte[] palmImage,
        string originalFileName,
        string? personId = null,
        float detectionConfidence = 0);
}
