// =====================================================================================
// REAL-TIME SCENARIO: IoT telemetry ingestion gateway
// -------------------------------------------------------------------------------------
// A gateway receives ~50,000 sensor packets/second like "DEV-0042|23.75|OK". Allocating a
// string[] from Split() + strings for every field for every packet creates GC pressure and
// latency spikes. Understanding stack vs heap lets us parse with ZERO heap allocations.
//
// Interview talking points:
//   - STACK: per-thread, LIFO, holds method frames: locals, parameters, return addresses.
//     Allocation = moving a pointer; freed automatically when the method returns. ~1 MB/thread.
//   - HEAP (managed): shared, GC-managed. Holds all reference-type objects, boxed values,
//     arrays, strings, closures' captured variables, async state machines (when they yield).
//   - "Value types live on the stack" is a SIMPLIFICATION: a value type lives wherever its
//     container lives. A struct field inside a class lives on the heap; a local int captured
//     by a lambda is hoisted into a heap-allocated closure.
//   - Boxing = copying a value type into a new heap object (object/interface/non-generic
//     collections). Unboxing = type check + copy back.
//   - Span<T>/ReadOnlySpan<T> are ref structs: stack-only views over memory (array, string,
//     stackalloc, native memory). They cannot be boxed, captured, or used across await.
//   - stackalloc allocates a small buffer on the stack - keep it small (e.g. < 1 KB).
// =====================================================================================

using System.Buffers.Text;
using System.Collections;
using System.Globalization;
using System.Text;

namespace CSharpConcepts.LanguageAndRuntime.StackAndHeap;

public readonly record struct TelemetryReading(int DeviceNumber, double Temperature, bool IsHealthy);

/// <summary>Reference type: lives on the heap, variables hold references to it.</summary>
public sealed class SensorDevice(string deviceId)
{
    public string DeviceId { get; } = deviceId;

    public double LastTemperature { get; set; }
}

/// <summary>Value type: copied on assignment / when passed by value.</summary>
public struct SensorCalibration
{
    public double Offset;
}

public static class TelemetryParsers
{
    /// <summary>Naive parser: string.Split allocates an array + 3 strings per packet.</summary>
    public static TelemetryReading ParseWithSplit(string packet)
    {
        var parts = packet.Split('|');
        return new TelemetryReading(
            int.Parse(parts[0].Replace("DEV-", string.Empty), CultureInfo.InvariantCulture),
            double.Parse(parts[1], CultureInfo.InvariantCulture),
            parts[2] == "OK");
    }

    /// <summary>Zero-allocation parser: slices a ReadOnlySpan over the original string.</summary>
    public static TelemetryReading ParseWithSpan(ReadOnlySpan<char> packet)
    {
        var firstPipe = packet.IndexOf('|');
        var deviceSpan = packet[..firstPipe]["DEV-".Length..];
        var rest = packet[(firstPipe + 1)..];
        var secondPipe = rest.IndexOf('|');

        return new TelemetryReading(
            int.Parse(deviceSpan, CultureInfo.InvariantCulture),
            double.Parse(rest[..secondPipe], CultureInfo.InvariantCulture),
            rest[(secondPipe + 1)..].SequenceEqual("OK"));
    }

    /// <summary>stackalloc: a temporary buffer for a checksum without touching the heap.</summary>
    public static int ComputeChecksum(ReadOnlySpan<char> packet)
    {
        Span<byte> buffer = packet.Length <= 256 ? stackalloc byte[256] : new byte[packet.Length * 3];
        var written = Encoding.UTF8.GetBytes(packet, buffer);
        var checksum = 0;
        foreach (var b in buffer[..written])
        {
            checksum = (checksum * 31) + b;
        }

        return checksum;
    }

    /// <summary>Utf8Formatter writes numbers straight into a stack buffer.</summary>
    public static string FormatAck(int deviceNumber)
    {
        Span<byte> utf8 = stackalloc byte[32];
        Utf8Formatter.TryFormat(deviceNumber, utf8, out var written);
        return $"ACK:{Encoding.UTF8.GetString(utf8[..written])}";
    }
}

public static class BoxingExamples
{
    /// <summary>Non-generic ArrayList boxes every int (heap allocation per Add).</summary>
    public static long SumWithArrayList(int count)
    {
        var list = new ArrayList();
        for (var i = 0; i < count; i++) list.Add(i);       // box
        long sum = 0;
        foreach (var item in list) sum += (int)item!;       // unbox
        return sum;
    }

    /// <summary>Generic List&lt;int&gt; stores ints inline in its backing array: no boxing.</summary>
    public static long SumWithGenericList(int count)
    {
        var list = new List<int>(count);
        for (var i = 0; i < count; i++) list.Add(i);
        long sum = 0;
        foreach (var item in list) sum += item;
        return sum;
    }
}
