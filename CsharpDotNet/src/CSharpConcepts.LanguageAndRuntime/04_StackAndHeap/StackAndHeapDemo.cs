using CSharpConcepts.LanguageAndRuntime.Infrastructure;

namespace CSharpConcepts.LanguageAndRuntime.StackAndHeap;

public sealed class StackAndHeapDemo : IConceptDemo
{
    public string Category => "Memory";

    public string Title => "Stack vs Heap (IoT telemetry gateway)";

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        DemoConsole.Section("Value vs reference semantics when passing to methods");
        var calibration = new SensorCalibration { Offset = 0.5 };   // struct local: lives in the stack frame
        var device = new SensorDevice("DEV-0042");                  // reference on stack -> object on heap
        Recalibrate(calibration, device);
        DemoConsole.Info($"Caller's struct offset unchanged: {calibration.Offset}; class object changed: {device.LastTemperature}");

        DemoConsole.Section("Closures hoist locals to the heap");
        var alertThreshold = 40.0; // captured -> compiler generates a heap-allocated closure class
        Func<double, bool> isOverheating = t => t > alertThreshold;
        alertThreshold = 30.0;     // the lambda sees the change: it shares the hoisted variable
        DemoConsole.Info($"isOverheating(35) after threshold changed to 30: {isOverheating(35)}");

        DemoConsole.Section("Allocations: Split() vs Span<T> parsing of 100,000 packets");
        const string packet = "DEV-0042|23.75|OK";
        const int iterations = 100_000;

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++) TelemetryParsers.ParseWithSplit(packet);
        var splitBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();
        TelemetryReading reading = default;
        for (var i = 0; i < iterations; i++) reading = TelemetryParsers.ParseWithSpan(packet);
        var spanBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        DemoConsole.Info($"Parsed: {reading}");
        DemoConsole.Info($"Split(): {splitBytes / 1024:N0} KB allocated | Span: {spanBytes / 1024:N0} KB allocated");

        DemoConsole.Section("stackalloc buffer for checksum + Utf8Formatter");
        DemoConsole.Info($"Checksum: {TelemetryParsers.ComputeChecksum(packet)}  {TelemetryParsers.FormatAck(reading.DeviceNumber)}");

        DemoConsole.Section("Boxing: ArrayList vs List<int> (1,000,000 items)");
        before = GC.GetAllocatedBytesForCurrentThread();
        BoxingExamples.SumWithArrayList(1_000_000);
        var boxedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        BoxingExamples.SumWithGenericList(1_000_000);
        var genericBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        DemoConsole.Info($"ArrayList (boxing): {boxedBytes / 1024 / 1024:N1} MB | List<int>: {genericBytes / 1024 / 1024:N1} MB");

        return Task.CompletedTask;
    }

    private static void Recalibrate(SensorCalibration calibration, SensorDevice device)
    {
        calibration.Offset = 99;      // modifies the COPY in this stack frame
        device.LastTemperature = 25.4; // modifies the shared heap object via the copied reference
    }
}
