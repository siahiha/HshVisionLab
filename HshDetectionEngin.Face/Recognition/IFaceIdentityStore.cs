namespace HshDetectionEngin.Face;

/// <summary>Identity operations borrowed by face processing. The caller owns the store.</summary>
internal interface IFaceIdentityStore
{
    FaceMatch IdentifyOrCreateUnknown(
        IReadOnlyList<float> embedding,
        float minimumSimilarity,
        float unknownSimilarity,
        byte[]? faceImage,
        string originalFileName,
        float detectionConfidence);

    FaceSample RegisterSample(
        string name,
        IReadOnlyList<float> embedding,
        byte[] faceImage,
        string originalFileName,
        string? personId = null,
        float detectionConfidence = 0,
        DateTime? createdAtUtc = null,
        bool isUnknown = false);

    void Save(string? path);
}
