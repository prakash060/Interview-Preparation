// =====================================================================================
// REAL-TIME SCENARIO: Report export service that writes files and uses a native printer SDK
// -------------------------------------------------------------------------------------
// The GC only manages MEMORY. File handles, sockets, DB connections, native buffers from a
// C SDK are UNMANAGED resources: the GC does not know they are scarce, so we must release
// them deterministically with IDisposable / IAsyncDisposable + using.
//
// Interview talking points:
//   - IDisposable.Dispose(): deterministic cleanup, called by `using`.
//   - Finalizer (~Class): non-deterministic safety net, runs on the finalizer thread, delays
//     collection by one GC cycle (object is promoted), never touch other managed objects in it.
//   - Prefer SafeHandle over writing finalizers yourself: it is critical-finalizable,
//     ref-counted and handles race conditions with P/Invoke.
//   - Full Dispose pattern: Dispose() -> Dispose(true) + GC.SuppressFinalize(this);
//     ~Finalizer -> Dispose(false). Only needed when the class DIRECTLY owns unmanaged state.
//   - Sealed classes owning only managed IDisposables: a simple Dispose() is enough.
//   - IAsyncDisposable for resources whose cleanup is I/O (flushing streams, DB connections).
// =====================================================================================

using System.Runtime.InteropServices;
using System.Text;

namespace CSharpConcepts.LanguageAndRuntime.GarbageCollection;

/// <summary>SafeHandle wrapping native memory (as a native printer SDK would hand back).</summary>
public sealed class NativePrintBufferHandle : SafeHandle
{
    public NativePrintBufferHandle(int sizeInBytes)
        : base(IntPtr.Zero, ownsHandle: true)
    {
        SetHandle(Marshal.AllocHGlobal(sizeInBytes));
        Size = sizeInBytes;
    }

    public int Size { get; }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        Marshal.FreeHGlobal(handle);
        DisposalLog.Record($"Native print buffer ({Size} bytes) freed");
        return true;
    }
}

/// <summary>
/// Full Dispose pattern - for an unsealed base class that directly owns an unmanaged
/// resource (here an OS handle simulated by a raw IntPtr) and managed disposables.
/// </summary>
public class LegacyPrinterConnection : IDisposable
{
    private IntPtr _nativeSession;              // unmanaged resource owned directly
    private readonly MemoryStream _spoolBuffer;  // managed IDisposable
    private bool _disposed;

    public LegacyPrinterConnection(string printerName)
    {
        PrinterName = printerName;
        _nativeSession = Marshal.AllocHGlobal(64);
        _spoolBuffer = new MemoryStream();
    }

    ~LegacyPrinterConnection()
    {
        // Safety net: runs only if the caller forgot to Dispose.
        Dispose(disposing: false);
    }

    public string PrinterName { get; }

    public void Print(string document)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _spoolBuffer.Write(Encoding.UTF8.GetBytes(document));
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this); // no need for the finalizer anymore -> cheaper GC
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;

        if (disposing)
        {
            // Called from Dispose(): safe to touch other managed objects.
            _spoolBuffer.Dispose();
        }

        // Always release unmanaged resources (from Dispose OR finalizer).
        if (_nativeSession != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_nativeSession);
            _nativeSession = IntPtr.Zero;
        }

        _disposed = true;
        DisposalLog.Record($"Printer '{PrinterName}' released (disposing={disposing})");
    }
}

/// <summary>Sealed + only managed resources -> simple Dispose, no finalizer.</summary>
public sealed class CsvReportExporter : IAsyncDisposable, IDisposable
{
    private readonly StreamWriter _writer;

    public CsvReportExporter(string filePath)
    {
        FilePath = filePath;
        _writer = new StreamWriter(filePath, append: false, Encoding.UTF8);
    }

    public string FilePath { get; }

    public Task WriteRowAsync(params string[] columns) => _writer.WriteLineAsync(string.Join(',', columns));

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync(); // flushes asynchronously
        DisposalLog.Record($"CSV exporter flushed & closed {Path.GetFileName(FilePath)} (async)");
    }

    public void Dispose()
    {
        _writer.Dispose();
        DisposalLog.Record($"CSV exporter closed {Path.GetFileName(FilePath)} (sync)");
    }
}

public static class DisposalLog
{
    private static readonly List<string> Entries = [];
    private static readonly Lock Sync = new();

    public static void Record(string entry)
    {
        lock (Sync) Entries.Add(entry);
    }

    public static IReadOnlyList<string> Drain()
    {
        lock (Sync)
        {
            var copy = Entries.ToList();
            Entries.Clear();
            return copy;
        }
    }
}
