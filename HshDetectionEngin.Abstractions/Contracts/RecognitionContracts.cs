using Emgu.CV;

namespace HshDetectionEngin;

/// <summary>One camera-owned recognizer. All image recognition and finalization run on its single completion worker.</summary>
public interface IRecognitionProcessor : IDisposable
{
    AnalysisDetection? Complete(Mat crop, AnalysisDetection trackedDetection);
    /// <summary>Create lightweight evidence for one track and completion cycle. Called by the queue
    /// when admitting a track, possibly while the worker is reading a different track.</summary>
    ITrackRecognitionSession? CreateTrackSession() => null;
    /// <summary>Commit identity changes only after generation/expiry validation.</summary>
    AnalysisDetection FinalizeResult(AnalysisDetection result) => result;
}

public interface ITrackRecognitionSession
{
    TrackRecognitionRead Read(Mat crop, AnalysisDetection detection);
}

/// <summary>All results refer to the current source frame. A pending read retains its
/// rejected evidence and may also qualify for the legacy single-frame decision.</summary>
public sealed record TrackRecognitionRead(AnalysisDetection Result, bool AwaitNextFrame = false,
    AnalysisDetection? SingleFrameFallback = null);

public sealed record SampleBufferStatus(
    AnalysisKind Kind,
    int Pending,
    int Capacity,
    int InFlight,
    long MemoryBytes,
    long Replaced,
    long Dropped,
    long Expired,
    long Retried,
    long Completed,
    double LastCompletionMs);

public sealed record SampleBufferEntry(AnalysisKind Kind, int? TrackId, string RoiName, string RecognitionName,
    string State, double AgeMs, int Attempts);
