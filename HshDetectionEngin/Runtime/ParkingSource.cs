using System.Globalization;
using Emgu.CV;

namespace HshDetectionEngin;

public sealed record ParkingLiveFrame(long Sequence, DateTime CapturedUtc, byte[] Jpeg);

internal sealed record ParkingSource(string Kind, string Address, string Transport)
{
    public static ParkingSource From(ParkingCamera camera) => Create(camera.SourceKind,
        (camera.SourceKind == "shared" ? camera.SharedCameraId : camera.SourceUrl) ?? "",
        camera.Transport);

    public static ParkingSource Create(string kind, string address, string transport)
    {
        if (kind == "usb")
            address = CameraSourceAddress.TryGetUsbIndex(address, out int index) ? index.ToString(CultureInfo.InvariantCulture)
                : address.ToUpperInvariant();
        return new(kind, address, kind == "rtsp" ? transport.ToLowerInvariant() : "");
    }

    public override string ToString() => Kind;
}

internal sealed record ParkingSourceFrame(Mat Image, long Session, long Sequence, DateTime CapturedUtc);

// A successful dequeue owns a newly decoded frame even if a parked scene has
// identical pixels. Negative session IDs cannot collide with managed cameras.
internal sealed class ParkingDecodedFrameClock
{
    private static long _nextSession;
    private readonly long _session = -Interlocked.Increment(ref _nextSession);
    private long _sequence;

    public ParkingSourceFrame Next(Mat image) => new(image, _session, Interlocked.Increment(ref _sequence), DateTime.UtcNow);
}
