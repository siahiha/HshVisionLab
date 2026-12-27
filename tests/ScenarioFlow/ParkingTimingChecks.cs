using System.Diagnostics;
using System.Text.Json;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using HshDetectionEngin;

internal static class ParkingTimingChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        check(ParkingSampler.NextSampleDue(1000, 1100, 1000) == 2000, "Fast checks respect the requested start-to-start interval.");
        check(ParkingSampler.NextSampleDue(1000, 2000, 1000) == 2000, "A check finishing exactly at its interval does not wait a second interval.");
        check(ParkingSampler.NextSampleDue(1000, 3450, 1000) == 3450, "Slow checks drop missed slots and add no idle interval after completing.");
        check(ParkingSampler.NextSampleDue(1000, 1100, 5000) == 6000, "Long intervals retain their configured spacing.");
        using (var still = new Mat(16, 16, DepthType.Cv8U, 3))
        using (var another = new Mat(16, 16, DepthType.Cv8U, 3))
        {
            still.SetTo(new MCvScalar(30, 60, 90)); another.SetTo(new MCvScalar(30, 60, 90));
            var clock = new ParkingDecodedFrameClock();
            var one = clock.Next(still); var two = clock.Next(another);
            byte[] fingerprint = [1, 2, 3];
            check(one.Session != 0 && one.Session == two.Session && two.Sequence > one.Sequence &&
                !ParkingSampler.IsRepeatedObservation(two.Session, two.Sequence, one.Session, one.Sequence, fingerprint, fingerprint),
                "Two newly decoded frames of an unchanged parked scene remain fresh observations.");
            check(ParkingSampler.IsRepeatedObservation(one.Session, one.Sequence, one.Session, one.Sequence, fingerprint, fingerprint),
                "Reusing the same source frame cannot add another occupancy vote or timestamp.");
            var restarted = new ParkingDecodedFrameClock().Next(still);
            check(restarted.Session != one.Session && restarted.Session < 0 && !ParkingSampler.IsRepeatedObservation(restarted.Session, restarted.Sequence, one.Session, one.Sequence, fingerprint, fingerprint),
                "A replacement standalone decoder has a distinct identity from its predecessor and managed cameras.");
            check(ParkingSampler.IsRepeatedObservation(0, 0, 0, 0, fingerprint, fingerprint),
                "Sources without decoded-frame identities retain the existing repeated-image protection.");
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var releaseA = new ManualResetEventSlim();
        using var releaseB = new ManualResetEventSlim();
        using var releaseC = new ManualResetEventSlim();
        using var pool = new ParkingDetectorPool<FakeDetector>(2);
        var a = new FakeDetector(); var b = new FakeDetector(); var c = new FakeDetector();
        var enteredA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredC = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var createdC = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var keys = new HashSet<(string Model, int InputSize)> { ("a", 960), ("b", 640), ("c", 416) };
        int active = 0, maximum = 0;
        int Work(FakeDetector detector, TaskCompletionSource entered, ManualResetEventSlim release)
        {
            detector.InUse++;
            int current = Interlocked.Increment(ref active);
            int previous;
            do { previous = maximum; } while (current > previous && Interlocked.CompareExchange(ref maximum, current, previous) != previous);
            entered.TrySetResult();
            try { release.Wait(stop.Token); return 1; }
            finally { Interlocked.Decrement(ref active); detector.InUse--; }
        }
        Task<int> first = Task.Run(() => pool.RunAsync(("a", 960), () => a, keys, d => Work(d, enteredA, releaseA), stop.Token));
        Task<int> second = Task.Run(() => pool.RunAsync(("b", 640), () => b, keys, d => Work(d, enteredB, releaseB), stop.Token));
        Task<int>? third = null;
        try
        {
            await Task.WhenAll(enteredA.Task, enteredB.Task).WaitAsync(stop.Token);
            check(active == 2, "Independent detector sizes proceed together instead of blocking each other behind one global model lock.");
            third = Task.Run(() => pool.RunAsync(("c", 416), () => { createdC.TrySetResult(); return c; }, keys, d => Work(d, enteredC, releaseC), stop.Token));
            await createdC.Task.WaitAsync(stop.Token);
            check(!enteredC.Task.IsCompleted && maximum == 2, "The preview and camera workers share a hard limit of two inference operations.");
            using var cancel = new CancellationTokenSource();
            bool executed = false;
            var queued = pool.RunAsync(("b", 640), () => throw new Exception("A cached detector was recreated."), keys, _ => { executed = true; return 0; }, cancel.Token);
            cancel.Cancel();
            try { await queued; check(false, "A cancelled model waiter executed."); }
            catch (OperationCanceledException) { check(!executed && b.InUse == 1, "A cancelled waiter cannot reuse an active session or leak its inference slot."); }
            pool.Retain(new HashSet<(string, int)> { ("b", 640), ("c", 416) });
            check(a.Disposals == 0 && pool.Count == 2, "Changing settings retires an active model without disposing it in use.");
            releaseA.Set(); await first;
            await enteredC.Task.WaitAsync(stop.Token);
            check(a.Disposals == 1 && maximum == 2, "A retired model is disposed once its owner finishes and the next waiting operation proceeds.");
            pool.Dispose();
            check(b.Disposals == 0 && c.Disposals == 0 && pool.Count == 0, "Shutdown waits for existing owners to release their models without retaining them in the cache.");
            releaseB.Set(); releaseC.Set();
            await Task.WhenAll(second, third);
            check(b.Disposals == 1 && c.Disposals == 1, "Both active models are released exactly once after shutdown.");
        }
        finally
        {
            releaseA.Set(); releaseB.Set(); releaseC.Set(); stop.Cancel();
            try { await Task.WhenAll(new[] { first, second, third }.OfType<Task<int>>()); } catch (OperationCanceledException) { }
        }
    }
    private sealed class FakeDetector : IDisposable
    {
        public int InUse, Disposals;
        public void Dispose() { if (InUse != 0) throw new Exception("Disposed an active detector."); Disposals++; }
    }

    // Offline only: compare configured detector/sizes and an installed compact
    // alternative, never connect to or print a source or modify configuration.
    public static void Benchmark(string configurationPath)
    {
        using var configuration = JsonDocument.Parse(File.ReadAllText(configurationPath));
        var choices = configuration.RootElement.EnumerateArray().Where(c => c.GetProperty("enabled").GetBoolean())
            .Select(c => (Model: c.GetProperty("model").GetString() ?? "", Size: c.GetProperty("inputSize").GetInt32()))
            .Where(c => c.Model.Length > 0)
            .Concat(VehicleModelCatalog.Enumerate().Where(m => m.Name == "yolox_nano.onnx")
                .Select(m => (Model: m.Name, Size: 416))).Distinct().Take(4).ToArray();
        using var frame = new Mat(360, 640, DepthType.Cv8U, 3);
        frame.SetTo(new MCvScalar(30, 60, 90));
        for (int i = 0; i < choices.Length; i++)
        {
            var choice = choices[i];
            var watch = Stopwatch.StartNew();
            using var detector = new OnnxVehicleDetector(choice.Model, choice.Size);
            long loaded = watch.ElapsedMilliseconds;
            var times = new List<long>();
            for (int repeat = 0; repeat < 3; repeat++)
            {
                watch.Restart();
                detector.Detect(frame, new VehicleColorSettings());
                times.Add(watch.ElapsedMilliseconds);
            }
            Console.WriteLine($"Detector {i + 1}: input={choice.Size}, loadMs={loaded}, runMs=[{string.Join(',', times)}], averageMs={times.Average():F0}");
        }
    }
}
