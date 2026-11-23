using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using HshDetectionEngin;

// Render the production preview with synthetic pixels; no capture or inference.
internal static class PreviewOverlayChecks
{
    private static object? Call(string method, object? instance, params object?[] args) =>
        typeof(CameraRuntime).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)!
            .Invoke(instance, args);

    public static void Run(Action<bool, string> check, string output)
    {
        Directory.CreateDirectory(output);
        using var runtime = new CameraRuntime(new CameraSettings
        {
            Id = "overlay-test", Name = "دوربین آزمایشی", Enabled = false, DrawBoxes = true,
            DetectionOverlayHoldMs = 60000
        });
        var sourceSize = new Size(1280, 720);
        using var source = new Mat(sourceSize, DepthType.Cv8U, 3);
        source.SetTo(new MCvScalar(70, 85, 95));
        CvInvoke.Rectangle(source, new Rectangle(320, 340, 640, 230), new MCvScalar(115, 125, 135), -1);
        CvInvoke.Rectangle(source, new Rectangle(480, 470, 250, 60), new MCvScalar(225, 230, 235), -1);
        AnalysisDetection[] detections =
        [
            new(AnalysisKind.Plate, "۱۲ ب ۳۴۵ ۶۷", .96f, new Rectangle(480, 470, 250, 60),
                Metadata: new Dictionary<string, object?> { ["PlateText"] = "۱۲ ب ۳۴۵ ۶۷", ["Accepted"] = true }),
            new(AnalysisKind.Face, "فرد آزمایشی", .93f, new Rectangle(930, 210, 100, 125))
        ];
        Call("UpdatePlateOverlays", runtime, source, detections);
        Call("UpdateAnalysisOverlays", runtime, (object)detections);
        typeof(CameraRuntime).GetField("_running", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(runtime, true);
        Bitmap? delivered = null;
        runtime.FrameReady += (_, bitmap) => { delivered?.Dispose(); delivered = bitmap; };
        float previousFont = 0;
        try
        {
            foreach (Size size in new[] { new Size(320, 180), new Size(640, 360), sourceSize })
            {
                runtime.ConfigurePreview(size);
                using var frame = source.Clone();
                object?[] renderArgs = [frame, 0L, 1L, null];
                Call("PublishPreview", runtime, renderArgs);
                (renderArgs[3] as Mat)?.Dispose();
                check(delivered?.Size == size, $"Preview must retain requested dimensions: {size}");
                delivered!.Save(Path.Combine(output, $"preview-{size.Width}.png"), ImageFormat.Png);
                using var font = (Font)Call("CreateOverlayFont", null, size, 1f)!;
                check(font.Size > previousFont && font.Size <= 17f, "Labels must grow with the preview, without enlarging full-size text");
                previousFont = font.Size;
            }

            foreach (Size size in new[] { new Size(320, 180), new Size(180, 320), new Size(640, 160) })
            {
                using var font = (Font)Call("CreateOverlayFont", null, size, 1f)!;
                check(font.Size <= 10f, "Small or shallow previews must use compact labels");
                foreach (RectangleF detection in new[] { new RectangleF(0, 0, 30, 30), new RectangleF(size.Width - 30, size.Height - 30, 30, 30) })
                {
                    var label = (RectangleF)Call("PlaceOverlayLabel", null, size, detection, new SizeF(900, 26), 2f)!;
                    check(label.Left >= 0 && label.Top >= 0 && label.Right <= size.Width && label.Bottom <= size.Height,
                        "Long labels at frame edges must stay inside the image");
                    check(!label.IntersectsWith(detection), "Labels must stay outside detection boxes when space permits");
                }

                // Pixel bounds catch regressions to a large fixed-size status strip.
                using var status = new Bitmap(size.Width, size.Height);
                using (var graphics = Graphics.FromImage(status)) graphics.Clear(Color.Black);
                runtime.Settings.Name = new string('W', 300);
                Call("DrawOverlay", runtime, status);
                int bottom = 0;
                for (int y = 0; y < size.Height; y++)
                for (int x = 0; x < size.Width; x++)
                    if ((status.GetPixel(x, y).ToArgb() & 0xffffff) != 0) bottom = y;
                check(bottom <= 20, "Small preview status must remain a single compact line");
                status.Save(Path.Combine(output, $"long-status-{size.Width}x{size.Height}.png"), ImageFormat.Png);
            }
        }
        finally
        {
            delivered?.Dispose();
            typeof(CameraRuntime).GetField("_running", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(runtime, false);
        }
        Console.WriteLine($"Preview render samples: {output}");
    }
}
