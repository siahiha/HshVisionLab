using System.Drawing;
using Emgu.CV;

namespace HshDetectionEngin;

/// <summary>Holds the original frame for delayed inline decisions. Owned by the camera inference thread.</summary>
internal sealed class InlinePlateReadBuffer : IDisposable
{
    private const int MaxTracks = 32;
    private const long MaxBytes = 64L * 1024 * 1024;
    internal const int WaitMilliseconds = 3000;
    private readonly Dictionary<Guid, Sample> _pending = [];
    private long _bytes;

    private sealed record Sample(
        AnalysisDetection Detection,
        Mat Frame,
        DateTime ObservedAt,
        long Sequence,
        long Deadline,
        long Bytes,
        bool HadAnotherRead);

    public bool CanPublish(AnalysisDetection detection, Mat source, DateTime observedAt, long sequence, long now)
    {
        if (detection.PlateFollowUp is not { } review) return true;
        if (review.AlreadyRecognized) return false;
        if (detection.Metadata?.GetValueOrDefault("PlateReadAttempted") is not true) return false;
        if (!review.AwaitNextFrame)
        {
            Remove(review.TrackKey);
            return true;
        }
        bool hadAnotherRead = _pending.TryGetValue(review.TrackKey, out var existing);
        if (existing?.Sequence == sequence) return false;
        if (hadAnotherRead) Remove(review.TrackKey);
        long bytes = (long)source.Rows * source.Step;
        if (_pending.Count >= MaxTracks || bytes > MaxBytes - _bytes) return true;
        // A Mat view retains the immutable raw frame after the inference pass releases its header.
        var retained = new Mat(source, new Rectangle(Point.Empty, source.Size));
        _pending.Add(review.TrackKey, new(detection, retained, observedAt, sequence, now + WaitMilliseconds, bytes, hadAnotherRead));
        _bytes += bytes;
        return false;
    }

    public void Flush(long now, Action<AnalysisDetection, Mat, DateTime, long> publish)
    {
        if (_pending.Count == 0) return;
        foreach (var key in _pending.Where(p => p.Value.Deadline <= now).Select(p => p.Key).ToArray())
        {
            var sample = _pending[key];
            try
            {
                var result = sample.Detection;
                if (!sample.HadAnotherRead && result.PlateFollowUp is { FirstRead: true, AcceptSingleFrame: true })
                {
                    var metadata = new Dictionary<string, object?>(result.Metadata!)
                    {
                        ["Accepted"] = true,
                        ["RejectionReason"] = null,
                        ["TextValid"] = true
                    };
                    result = result with { Metadata = metadata };
                }
                publish(result with { PlateFollowUp = null }, sample.Frame, sample.ObservedAt, sample.Sequence);
            }
            finally { Remove(key); }
        }
    }

    private void Remove(Guid key)
    {
        if (!_pending.Remove(key, out var sample)) return;
        _bytes -= sample.Bytes;
        sample.Frame.Dispose();
    }

    public void Dispose()
    {
        foreach (var sample in _pending.Values) sample.Frame.Dispose();
        _pending.Clear();
        _bytes = 0;
    }
}
