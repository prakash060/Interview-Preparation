// =====================================================================================
// REAL-TIME SCENARIO: Importing a supplier price feed and charging customers
// -------------------------------------------------------------------------------------
// Compilable reference code for the exception-handling best practices interviewers ask about.
//
//  1. Exceptions are for EXCEPTIONAL situations - use Try-pattern / Result for expected ones.
//  2. Guard clauses with ArgumentNullException.ThrowIfNull / ArgumentException.ThrowIf... .
//  3. `throw;` preserves the stack trace; `throw ex;` RESETS it (never do that).
//  4. Wrap low-level exceptions in meaningful ones and keep the InnerException.
//  5. Exception filters (`catch ... when`) decide without unwinding the stack and are great
//     for logging-without-catching.
//  6. Catch specific exceptions; never swallow `catch (Exception) { }` silently.
//  7. Clean up with using/finally; don't use exceptions for control flow in hot paths.
//  8. ExceptionDispatchInfo to rethrow an exception captured on another thread intact.
//  9. Async: exceptions surface when the Task is awaited; Task.WhenAll throws the FIRST,
//     inspect task.Exception.InnerExceptions for all.
// 10. Centralise HTTP translation (IExceptionHandler) - endpoints stay free of try/catch.
// =====================================================================================

using System.Globalization;
using System.Runtime.ExceptionServices;

namespace CSharpConcepts.WebApi.ExceptionHandling;

public sealed class PriceFeedImportException(string message, Exception innerException) : Exception(message, innerException);

public sealed record PriceImportResult(int Imported, IReadOnlyList<string> RejectedLines);

public static class ExceptionHandlingBestPractices
{
    /// <summary>Used by /api/errors/unhandled to show a genuine bug reaching the global handler.</summary>
    public static decimal ParseLegacyPriceFeed(string raw) => decimal.Parse(raw, CultureInfo.InvariantCulture);

    /// <summary>(1) Expected bad data -> Try-pattern, collect rejects, no exceptions per line.</summary>
    public static PriceImportResult ImportPriceFeed(IEnumerable<string> csvLines)
    {
        ArgumentNullException.ThrowIfNull(csvLines); // (2) guard clause

        var imported = 0;
        var rejected = new List<string>();
        foreach (var line in csvLines)
        {
            var parts = line.Split(',');
            if (parts.Length == 2 && decimal.TryParse(parts[1], NumberStyles.Number, CultureInfo.InvariantCulture, out _))
            {
                imported++;
            }
            else
            {
                rejected.Add(line);
            }
        }

        return new PriceImportResult(imported, rejected);
    }

    /// <summary>(3)(4)(5) Filter for logging, wrap with context, preserve inner exception.</summary>
    public static async Task<string> DownloadSupplierFeedAsync(HttpClient client, Uri feedUri, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return await client.GetStringAsync(feedUri, cancellationToken);
        }
        catch (HttpRequestException ex) when (LogAndContinue(logger, ex, feedUri))
        {
            throw; // never reached: the filter returns false, so the stack is not unwound
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound)
        {
            throw new PriceFeedImportException($"Supplier feed {feedUri} does not exist (yet).", ex); // keep inner
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Supplier feed {feedUri} timed out."); // timeout, not caller cancellation
        }
    }

    /// <summary>(3) `throw;` vs `throw ex;`</summary>
    public static void ChargeCustomer(Action charge, ILogger logger)
    {
        try
        {
            charge();
        }
        catch (InvalidOperationException ex)
        {
            logger.LogError(ex, "Charge failed");
            throw;        // CORRECT: original stack trace preserved
            // throw ex;  // WRONG: stack trace now starts here, root cause lost
        }
    }

    /// <summary>(8) Rethrow an exception captured elsewhere without losing its stack.</summary>
    public static void RethrowCaptured(ExceptionDispatchInfo? captured) => captured?.Throw();

    /// <summary>(9) Observe ALL failures from parallel work, not just the first.</summary>
    public static async Task<IReadOnlyList<string>> NotifyWarehousesAsync(IEnumerable<Func<Task>> notifications)
    {
        var all = Task.WhenAll(notifications.Select(n => n()));
        try
        {
            await all;
            return [];
        }
        catch
        {
            return [.. all.Exception!.InnerExceptions.Select(e => e.Message)];
        }
    }

    private static bool LogAndContinue(ILogger logger, Exception ex, Uri feedUri)
    {
        logger.LogWarning(ex, "Supplier feed download failed for {FeedUri}", feedUri);
        return false;
    }
}
