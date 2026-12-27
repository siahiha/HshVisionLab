using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;

namespace HshDetectionEngin.Capture;

public sealed record UsbCameraDevice(string Id, string Name, int Index);

public static partial class CameraSourceSetup
{
    private static readonly Guid DeviceEnumeratorClass = new("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
    private static readonly Guid VideoInputCategory = new("860BB310-5D01-11D0-BD3B-00A0C911CE86");

    public static bool IsUsbSource(string? source) => CameraSourceAddress.IsUsb(source);

    internal static int ResolveUsbIndex(string source)
    {
        if (CameraSourceAddress.TryGetUsbIndex(source, out int index)) return index;
        return ListUsbDevices().FirstOrDefault(device =>
            source.Equals(device.Id, StringComparison.OrdinalIgnoreCase))?.Index ?? -1;
    }

    internal static string? FindUsbAlias(string source)
    {
        if (CameraSourceAddress.TryGetUsbIndex(source, out int index))
            return ListUsbDevices().FirstOrDefault(device => device.Index == index)?.Id;
        int resolved = ResolveUsbIndex(source);
        return resolved < 0 ? null : resolved.ToString(CultureInfo.InvariantCulture);
    }

    // Enumerate DirectShow's monikers in native order. OpenCV indexes this list
    // before inspecting each moniker, so a failed property read must not shift later indexes.
    public static IReadOnlyList<UsbCameraDevice> ListUsbDevices()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var devices = new List<UsbCameraDevice>();
        var factory = (ICreateDevEnum)Activator.CreateInstance(Type.GetTypeFromCLSID(DeviceEnumeratorClass, true)!)!;
        IEnumMoniker? enumerator = null;
        try
        {
            Guid category = VideoInputCategory;
            int result = factory.CreateClassEnumerator(ref category, out enumerator, 0);
            Marshal.ThrowExceptionForHR(result);
            if (result != 0 || enumerator is null) return devices;
            var item = new IMoniker[1];
            for (int index = 0; enumerator.Next(1, item, IntPtr.Zero) == 0; index++)
            {
                object? properties = null;
                try
                {
                    Guid bagInterface = typeof(IPropertyBag).GUID;
                    item[0].BindToStorage(null!, null!, ref bagInterface, out properties);
                    var bag = (IPropertyBag)properties;
                    string? name = ReadProperty(bag, "FriendlyName");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string? path = ReadProperty(bag, "DevicePath");
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        try { item[0].GetDisplayName(null!, null!, out path); }
                        catch (COMException) { path = null; }
                    }
                    string id = string.IsNullOrWhiteSpace(path)
                        ? index.ToString(CultureInfo.InvariantCulture)
                        : CameraSourceAddress.UsbPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
                    devices.Add(new(id, name, index));
                }
                catch (COMException) { /* A device may disappear during enumeration. */ }
                finally
                {
                    if (properties is not null) Marshal.ReleaseComObject(properties);
                    Marshal.ReleaseComObject(item[0]);
                }
            }
        }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
            Marshal.ReleaseComObject(factory);
        }
        return devices;
    }

    private static string? ReadProperty(IPropertyBag bag, string property) =>
        bag.Read(property, out object? value, IntPtr.Zero) == 0 ? value as string : null;

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig] int CreateClassEnumerator(ref Guid category, out IEnumMoniker? enumerator, int flags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig]
        int Read([MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.Struct)] out object? value, IntPtr errorLog);
    }
}
