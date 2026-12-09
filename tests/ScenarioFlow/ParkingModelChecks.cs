using System.Drawing;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using HshDetectionEngin;
using System.Reflection;

internal static class ParkingModelChecks
{
    public static void Run(Action<bool, string> check, string? imagePath)
    {
        var catalog = VehicleModelCatalog.Enumerate().Where(model => model.Capability == "VehicleDetection").ToArray();
        check(catalog.Select(model => (model.Name, model.InputWidth, model.InputHeight)).SequenceEqual(
            [("yolox_nano.onnx", 416, 416), ("yolox_s.onnx", 640, 640), ("yolox_m.onnx", 640, 640)]),
            "The installed vehicle detectors must expose their native sizes in default selection order.");
        using var image = new Mat(240, 320, DepthType.Cv8U, 3);
        image.SetTo(new MCvScalar(0, 0, 0));
        if (imagePath is not null)
        {
            if (!File.Exists(imagePath)) throw new ArgumentException("Supply an existing image file.");
            try { CvInvoke.Imdecode(File.ReadAllBytes(imagePath), ImreadModes.ColorBgr, image); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("Unable to read the comparison image.");
            }
            check(!image.IsEmpty, "The comparison image must decode successfully.");
        }
        var settings = new VehicleColorSettings();
        var bounds = new Rectangle(Point.Empty, image.Size);
        foreach (var model in catalog)
        {
            int[] expected = model.Name == "yolox_nano.onnx" ? [416, 640, 960] : [640, 960];
            check(VehicleModelCatalog.InputSizes(model.Name).SequenceEqual(expected),
                $"{model.Name} must publish the installed native and larger input sizes.");
        }
        foreach (var model in catalog)
        foreach (int size in VehicleModelCatalog.InputSizes(model.Name))
        {
            using var detector = new OnnxVehicleDetector(model.Name, size);
            var boxes = detector.Detect(image, settings);
            check(boxes.All(box => box.ClassId is 2 or 5 or 7 && bounds.Contains(box.Bounds) &&
                box.Score >= settings.VehicleDetectionConfidence && box.Score <= 1),
                $"{model.Name} produced an invalid vehicle box, class or score.");
            if (imagePath is null) check(boxes.Count == 0, $"{model.Name} detected a vehicle in a blank frame.");
            Console.WriteLine($"{model.Name} {size}x{size}: vehicles={boxes.Count}");
            foreach (var box in boxes)
            {
                string label = box.ClassId switch { 2 => "car", 5 => "bus", 7 => "truck", _ => throw new InvalidDataException("Unexpected vehicle class.") };
                var b = box.Bounds;
                Console.WriteLine(FormattableString.Invariant(
                    $"  {label} {box.Score:F3} xywh=({(double)b.X / image.Width:F3},{(double)b.Y / image.Height:F3},{(double)b.Width / image.Width:F3},{(double)b.Height / image.Height:F3})"));
            }
        }
    }

    public static async Task CheckSamplerAsync(Action<bool, string> check, string imagePath)
    {
        // Borrow exactly the same source pixels through the shared-camera path.
        using var image = CvInvoke.Imread(imagePath, ImreadModes.ColorBgr);
        var source = new ParkingUsbFrameChecks.TestCameraSource();
        using var runtime = new CameraRuntime(new CameraSettings { Id = "size-source", SourceUrl = "0" }, source);
        runtime.Start();
        var camera = new ParkingCamera { Id = "size-check", SourceKind = "shared", SharedCameraId = "size-source",
            Model = "yolox_nano.onnx", InputSize = 640 };
        using var sampler = new ParkingSampler(() => [camera], _ => runtime, () => true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var baseline = new Dictionary<int, IReadOnlyList<ParkingBox>>();
        foreach (int size in new[] { 640, 960, 416, 640 })
        {
            if (!baseline.TryGetValue(size, out var expected))
            {
                using var detector = new OnnxVehicleDetector(camera.Model, size);
                expected = detector.Detect(image, new VehicleColorSettings()).Select(vehicle => new ParkingBox(
                    (double)vehicle.Bounds.X / image.Width, (double)vehicle.Bounds.Y / image.Height,
                    (double)vehicle.Bounds.Width / image.Width, (double)vehicle.Bounds.Height / image.Height,
                    vehicle.ClassId, vehicle.Score)).ToArray();
                baseline[size] = expected;
            }
            var pending = sampler.PreviewAsync(camera with { InputSize = size }, timeout.Token);
            await source.WaitForParkingReader(timeout.Token);
            source.Publish(image);
            var sample = await pending;
            check(sample is { Status: "ok" } && sample.Boxes.SequenceEqual(expected),
                $"A {size}-pixel draft preview must match direct inference at that exact size.");
            var cache = (System.Collections.IDictionary)typeof(ParkingSampler)
                .GetField("_detectors", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sampler)!;
            check(cache.Count <= 2, "Size switching retains the saved session and at most one draft session.");
        }
    }
}
