using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Security.Cryptography;

namespace HshDetectionService;

public sealed class ArtifactStore : IArtifactPathResolver
{
    private readonly ServicePaths _paths;
    internal object RejectedPlateImageGate { get; } = new();

    public ArtifactStore(ServicePaths paths) => _paths = paths;

    public EventArtifactDescriptor SaveBitmap(
        string eventId,
        string type,
        Bitmap bitmap,
        long sourceFrameSequence,
        DateTime retentionUntilUtc,
        DateTime occurredAtUtc,
        bool rejectedPlate = false)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (!IsEventDirectoryName(eventId))
            throw new ArgumentException("Invalid event directory name.", nameof(eventId));
        string artifactId = Guid.NewGuid().ToString("N");
        string root = rejectedPlate ? _paths.RejectedPlateArtifactDirectory : _paths.ArtifactDirectory;
        string directory = Path.Combine(root, LocalDay(occurredAtUtc), eventId);
        Directory.CreateDirectory(directory);
        string fileName = artifactId + ".jpg";
        string absolutePath = Path.Combine(directory, fileName);
        string temporaryPath = absolutePath + ".tmp";

        using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            bitmap.Save(stream, ImageFormat.Jpeg);
            stream.Flush(true);
        }

        File.Move(temporaryPath, absolutePath, true);
        FileInfo info = new(absolutePath);
        string hash;
        using (FileStream stream = File.OpenRead(absolutePath))
            hash = Convert.ToHexString(SHA256.HashData(stream));

        return new EventArtifactDescriptor
        {
            ArtifactId = artifactId,
            Type = type,
            ContentType = "image/jpeg",
            Width = bitmap.Width,
            Height = bitmap.Height,
            SourceFrameSequence = sourceFrameSequence,
            Sha256 = hash,
            SizeBytes = info.Length,
            RetentionUntilUtc = retentionUntilUtc,
            RelativePath = Path.GetRelativePath(_paths.Root, absolutePath),
            DownloadUrl = $"/api/v1/{(rejectedPlate ? "rejected-plates" : "events")}/{eventId}/artifacts/{artifactId}"
        };
    }

    public string Resolve(EventArtifactDescriptor artifact, bool rejectedPlate = false)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rejectedPlate ? _paths.RejectedPlateArtifactDirectory : _paths.Root)) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(_paths.Root, artifact.RelativePath));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Artifact path is outside the service data root.");
        return path;
    }

    private static string LocalDay(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool IsDay(string? name) =>
        DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool IsEventDirectoryName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name != "." && name != ".." &&
        !name.EndsWith('.') && !name.EndsWith(' ') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    public void DeleteObservationArtifacts(string eventId, DateTime occurredAtUtc, bool rejectedPlate = false) =>
        DeleteArtifacts(new DeletedEvent(eventId, occurredAtUtc, null), rejectedPlate);

    internal void DeleteArtifacts(DeletedEvent record, bool rejectedPlate = false)
    {
        if (!IsEventDirectoryName(record.EventId))
        {
            if (rejectedPlate)
                throw new InvalidDataException("Invalid rejected plate image directory name.");
            return;
        }
        // Prefer the stored day in case the service's time zone changed since capture.
        // An observation deleted before image metadata was committed has only its timestamp.
        string? storedDay = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(record.ArtifactPath)));
        string day = IsDay(storedDay) ? storedDay! : LocalDay(record.OccurredAtUtc);
        string root = rejectedPlate ? _paths.RejectedPlateArtifactDirectory : _paths.ArtifactDirectory;
        string dayDirectory = Path.Combine(root, day);
        if (rejectedPlate)
        {
            string directory = Path.Combine(dayDirectory, record.EventId);
            try
            {
                foreach (string part in new[] { root, dayDirectory, directory })
                {
                    var attributes = File.GetAttributes(part);
                    if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Unexpected rejected plate image directory.");
                }
            }
            catch (DirectoryNotFoundException) { return; }
            catch (FileNotFoundException) { return; }
            Directory.Delete(directory, recursive: true);
            return;
        }
        TryDeleteDirectory(Path.Combine(dayDirectory, record.EventId), dayDirectory);
        if (!IsDay(record.EventId))
            TryDeleteDirectory(Path.Combine(_paths.ArtifactDirectory, record.EventId));
    }

    private static bool IsLink(string directory) => (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;

    private static void TryDeleteDirectory(string directory, string? dayDirectory = null)
    {
        try
        {
            if (dayDirectory is not null && (!Directory.Exists(dayDirectory) || IsLink(dayDirectory)))
                return;
            if (Directory.Exists(directory)) Directory.Delete(directory, !IsLink(directory));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void DeleteExpired(DateTime utcNow)
    {
        if (!Directory.Exists(_paths.ArtifactDirectory)) return;
        foreach (string directory in Directory.EnumerateDirectories(_paths.ArtifactDirectory))
        {
            try
            {
                if (IsLink(directory)) continue;
                if (IsDay(Path.GetFileName(directory)))
                {
                    foreach (string eventDirectory in Directory.EnumerateDirectories(directory))
                        if (Directory.GetLastWriteTimeUtc(eventDirectory) < utcNow.AddDays(-1))
                            TryDeleteDirectory(eventDirectory);
                    // This also tolerates a new event arriving in the meantime.
                    if (!Directory.EnumerateFileSystemEntries(directory).Any())
                        Directory.Delete(directory);
                }
                else if (Directory.GetLastWriteTimeUtc(directory) < utcNow.AddDays(-1))
                    TryDeleteDirectory(directory);
            }
            catch { }
        }
    }
}
