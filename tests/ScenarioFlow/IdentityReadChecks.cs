using HshDetectionEngin.Identity;

internal static class IdentityReadChecks
{
    public static void Run(Action<bool, string> check, string root)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "people.db");
        var created = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        byte[] image = [1, 2, 3];
        float[] vector = [3, 4];
        IdentityPersonRecord person;
        IdentityFaceSampleRecord face;
        IdentityPalmSampleRecord palm;
        using (var store = IdentityDatabase.Load(path))
        {
            person = store.CreatePerson("Sample");
            store.CreatePerson("Other", isUnknown: true);
            face = store.RegisterFaceSample(person.Name, vector, image, "one.png", person.Id, .75f, created);
            store.RegisterFaceSample(person.Name, [-1, 0], [4], "two.jpg", person.Id, .5f, created);
            palm = store.RegisterPalmSample(person.Name, vector, image, "hand.jpg", person.Id, .8f, created);
        }

        using var reopened = IdentityDatabase.Load(path);
        var people = reopened.GetPeople();
        check(people.Count == 2 && people[0].Id == person.Id && people[1].IsUnknown &&
              people[0].PersonNumber < people[1].PersonNumber, "People should retain their number order and unknown flag");
        var faces = reopened.GetFaceSamples(personId: person.Id);
        check(faces.Count == 2 && faces[0].Id == face.Id && faces[0].SampleNumber < faces[1].SampleNumber &&
              faces.All(f => f.FaceImage.Length == 0), "Default face queries should omit images and keep sample order");
        check(faces[0].OriginalFileName == "one.png" && faces[0].FileExtension == ".png" &&
              faces[0].CreatedAtUtc == created && faces[0].DetectionConfidence == .75f &&
              faces[0].Embedding.SequenceEqual(vector) && reopened.GetFaceImage(face.Id).SequenceEqual(image),
            "Face metadata, vectors and requested images should survive reopening");
        var hand = reopened.GetPalmSamples(person.Id).Single();
        check(hand.Id == palm.Id && hand.PersonId == person.Id && hand.OriginalFileName == "hand.jpg" &&
              hand.CreatedAtUtc == created && hand.DetectionConfidence == .8f &&
              hand.Embedding.SequenceEqual(vector) && hand.PalmImage.SequenceEqual(image),
            "Palm queries should include images, vectors and metadata");
        check(reopened.GetPalmSamples(people[1].Id).Count == 0 && reopened.GetFaceSamples(true, people[1].Id).Count == 0,
            "Samples should be filtered by person");
        check(reopened.IdentifyFace([1, 0], .6f)?.MatchedSampleId == face.Id &&
              reopened.IdentifyFace([1, 0], MathF.BitIncrement(.6f)) is null,
            "The exact similarity threshold should be inclusive");
        check(reopened.IdentifyKnownPalm([0, 0], 0)?.Similarity == 0 &&
              reopened.IdentifyKnownPalm([1], 0)?.Similarity == 0,
            "Zero and mismatched vectors should have zero similarity");
    }
}
