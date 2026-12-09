using System.Globalization;

namespace HshDetectionEngin;

public static class CameraSourceAddress
{
    public const string UsbPrefix = "usb:";

    public static bool TryGetUsbIndex(string? source, out int index) =>
        int.TryParse(source, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index >= 0;

    public static bool IsUsb(string? source) =>
        source is { Length: > 0 and <= 8192 } && TryGetUsbIndex(source, out _) || source is { Length: 68 } &&
        source.StartsWith(UsbPrefix, StringComparison.OrdinalIgnoreCase) &&
        source.AsSpan(UsbPrefix.Length).IndexOfAnyExcept("0123456789ABCDEFabcdef") == -1;

    public static bool IsRtsp(string? source) => !string.IsNullOrWhiteSpace(source) &&
        source.Length <= 8192 && !source.Any(char.IsControl) &&
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "rtsp" or "rtsps" && uri.Host.Length > 0;
}
