using HshDetectionEngin.Identity;

namespace HshDetectionEngin.Face;

/// <summary>Compatibility adapter over the shared identity database.</summary>
public sealed class FaceDatabase : IDisposable, IFaceIdentityStore
{
    public const int MaxSamplesPerPerson = IdentityDatabase.MaxSamplesPerPerson;
    private readonly IdentityDatabase _store;
    private readonly bool _ownsStore;

    private FaceDatabase(IdentityDatabase store, bool ownsStore)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _ownsStore = ownsStore;
    }

    public string DatabasePath => _store.DatabasePath;

    public static FaceDatabase Load(string path) => new(IdentityDatabase.Load(path), true);

    public static FaceDatabase FromStore(IdentityDatabase store) => new(store, false);

    public IReadOnlyList<FaceIdentity> Identities => _store.GetPeople().Select(MapPerson).ToArray();

    public IReadOnlyList<FaceSample> GetSamples(bool includeImages = false) => _store.GetFaceSamples(includeImages).Select(MapSample).ToArray();

    public byte[] GetFaceImage(string sampleId) => _store.GetFaceImage(sampleId);

    public FaceIdentity CreatePerson(string name, bool isUnknown = false) => MapPerson(_store.CreatePerson(name, isUnknown));

    public FaceSample RegisterSample(
        string name,
        IReadOnlyList<float> embedding,
        byte[] faceImage,
        string originalFileName,
        string? personId = null,
        float detectionConfidence = 0,
        DateTime? createdAtUtc = null,
        bool isUnknown = false) =>
        MapSample(_store.RegisterFaceSample(name, embedding, faceImage, originalFileName, personId, detectionConfidence, createdAtUtc, isUnknown));

    public void Register(string name, IReadOnlyList<float> embedding) => RegisterSample(name, embedding, [1], "legacy.jpg");

    public FaceMatch? Identify(IReadOnlyList<float> embedding, float minimumSimilarity = 0.40f) => MapMatch(_store.IdentifyFace(embedding, minimumSimilarity));

    public FaceMatch IdentifyOrCreateUnknown(
        IReadOnlyList<float> embedding,
        float minimumSimilarity = 0.40f,
        float unknownSimilarity = 0.35f,
        byte[]? faceImage = null,
        string originalFileName = "runtime-face.jpg",
        float detectionConfidence = 0) =>
        MapMatch(_store.IdentifyOrCreateUnknown(embedding, minimumSimilarity, unknownSimilarity, faceImage, originalFileName, detectionConfidence))!;

    public bool Rename(string id, string name) => _store.RenamePerson(id, name);

    public bool Remove(string id) => _store.RemovePerson(id);

    public bool RemoveSample(string sampleId) => _store.RemoveFaceSample(sampleId);

    public bool MoveSample(string sampleId, string targetPersonId) => _store.MoveFaceSample(sampleId, targetPersonId);

    public bool MergePeople(string targetPersonId, string sourcePersonId) => _store.MergePeople(targetPersonId, sourcePersonId);

    public IReadOnlyList<FaceSimilarityPair> FindSimilar(float minimumSimilarity = 0.40f, bool onlyDifferentPeople = false)
    {
        FaceSample[] samples = GetSamples(includeImages: true).ToArray();
        var result = new List<FaceSimilarityPair>();
        for (int i = 0; i < samples.Length; i++)
            for (int j = i + 1; j < samples.Length; j++)
            {
                if (onlyDifferentPeople && samples[i].PersonId == samples[j].PersonId) continue;
                float score = EmbeddingSimilarity.Cosine(samples[i].Embedding, samples[j].Embedding);
                if (score >= minimumSimilarity)
                    result.Add(new FaceSimilarityPair(samples[i], samples[j], score));
            }
        return result.OrderByDescending(item => item.Similarity).ToArray();
    }

    public void Save(string? path = null)
    {
        if (!string.IsNullOrWhiteSpace(path)) _store.Backup(path);
    }

    private FaceIdentity MapPerson(IdentityPersonRecord person) => new()
    {
        Id = person.Id,
        Name = person.Name,
        IsUnknown = person.IsUnknown,
        PersonNumber = person.PersonNumber,
        CreatedAtUtc = person.CreatedAtUtc,
        UpdatedAtUtc = person.UpdatedAtUtc,
        Samples = _store.GetFaceSamples(true, person.Id).Select(MapSample).ToList()
    };

    private static FaceSample MapSample(IdentityFaceSampleRecord sample) => new()
    {
        Id = sample.Id,
        PersonId = sample.PersonId,
        PersonNumber = sample.PersonNumber,
        PersonName = sample.PersonName,
        SampleNumber = sample.SampleNumber,
        OriginalFileName = sample.OriginalFileName,
        FileExtension = sample.FileExtension,
        CreatedAtUtc = sample.CreatedAtUtc,
        DetectionConfidence = sample.DetectionConfidence,
        FaceImage = sample.FaceImage.ToArray(),
        Embedding = sample.Embedding.ToArray()
    };

    private static FaceMatch? MapMatch(IdentityMatch? match) => match is null ? null : new FaceMatch(match.PersonId, match.Name, match.Similarity, match.PersonNumber, match.IsUnknown, match.MatchedSampleId);

    public void Dispose()
    {
        if (_ownsStore) _store.Dispose();
        GC.SuppressFinalize(this);
    }
}
