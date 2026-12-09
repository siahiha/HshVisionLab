using Emgu.CV;

namespace HshDetectionEngin.Capture;

public sealed class CameraSourceTestBusyException() : Exception("A camera image test is already running.") { }

public static partial class CameraSourceSetup
{
    private static readonly SemaphoreSlim TestSlot = new(1, 1);
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    public static bool IsTestableSource(string? source) =>
        CameraSourceAddress.IsUsb(source) || CameraSourceAddress.IsRtsp(source);

    public static bool MatchesRunningSource(IFrameSource runningSource, string runningTransport, string sourceUrl, string transport)
    {
        if (!runningSource.IsRunning) return false;
        if (!IsUsbSource(sourceUrl))
            return string.Equals(runningSource.Source, sourceUrl, StringComparison.Ordinal) &&
                   string.Equals(runningTransport, transport, StringComparison.OrdinalIgnoreCase);
        string current = runningSource.Source;
        if (!IsUsbSource(current)) return false;
        return SameUsbDevice(current, sourceUrl);
    }

    internal static bool SameUsbDevice(string current, string requested)
    {
        if (string.Equals(current, requested, StringComparison.OrdinalIgnoreCase)) return true;
        // A previously saved numeric source can refer to the same camera now
        // selected by hardware identity. Only resolve a device for mixed forms.
        bool indexedCurrent = CameraSourceAddress.TryGetUsbIndex(current, out int currentIndex);
        bool indexedDraft = CameraSourceAddress.TryGetUsbIndex(requested, out int draftIndex);
        if (indexedCurrent == indexedDraft) return indexedCurrent && currentIndex == draftIndex;
        return indexedCurrent ? currentIndex == ResolveUsbIndex(requested) : draftIndex == ResolveUsbIndex(current);
    }

    public static async Task<byte[]> TestAsync(string sourceUrl, string transport, IFrameSource? runningSource,
        CancellationToken cancellationToken)
    {
        if (!IsTestableSource(sourceUrl)) throw new ArgumentException("Invalid camera source.");
        cancellationToken.ThrowIfCancellationRequested();
        if (!TestSlot.Wait(0)) throw new CameraSourceTestBusyException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(FrameTimeout);
        CancellationToken token = timeout.Token;
        try
        {
            if (runningSource is not null)
            {
                try
                {
                    using Mat frame = await BorrowNextFrameAsync(runningSource, token).ConfigureAwait(false);
                    return ParkingSampler.PreviewJpeg(frame);
                }
                finally { TestSlot.Release(); }
            }

            // Return on timeout or disconnect even if a driver is blocked in
            // native code. The worker keeps the slot until its one-shot capture closes.
            Task<byte[]?> probe = Task.Run(() =>
            {
                try
                {
                    using Mat? frame = FrameSource.ReadSingleFrame(sourceUrl, transport, token);
                    return frame is null || token.IsCancellationRequested ? null : ParkingSampler.PreviewJpeg(frame);
                }
                catch (Exception) { return null; }
                finally { TestSlot.Release(); }
            });
            byte[]? jpeg = await probe.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return jpeg ?? throw new IOException("Could not read the camera image.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out waiting for a camera image.");
        }
    }

    private static async Task<Mat> BorrowNextFrameAsync(IFrameSource source, CancellationToken token)
    {
        var received = new TaskCompletionSource<Mat>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => received.TrySetCanceled(token));
        void CopyFrame(Mat borrowed)
        {
            if (received.Task.IsCompleted) return;
            try
            {
                Mat copy = borrowed.Clone();
                if (!received.TrySetResult(copy)) copy.Dispose();
            }
            catch (Exception) { received.TrySetException(new IOException("Could not copy the camera image.")); }
        }
        source.FrameAvailable += CopyFrame;
        try { return await received.Task.ConfigureAwait(false); }
        finally { source.FrameAvailable -= CopyFrame; }
    }
}
