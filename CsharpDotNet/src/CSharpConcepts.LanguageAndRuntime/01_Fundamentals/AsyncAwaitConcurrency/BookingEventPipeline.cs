// =====================================================================================
// REAL-TIME SCENARIO: Booking confirmation pipeline (producer / consumer)
// -------------------------------------------------------------------------------------
// The booking API must respond fast, while slow side-effects (sending e-mail/SMS, writing to
// the CRM) happen in the background. A bounded Channel<T> decouples the producer (API) from
// N consumers (workers) and applies BACK-PRESSURE when consumers fall behind, so memory does
// not grow without limit during a traffic spike.
//
// Interview talking points:
//   - Channel<T> is the modern async replacement for BlockingCollection<T>.
//   - Bounded + FullMode.Wait => producers await when the buffer is full (back-pressure).
//   - Writer.Complete() signals "no more items"; ReadAllAsync ends gracefully.
//   - Each consumer processes items sequentially; parallelism = number of consumers.
// =====================================================================================

using System.Collections.Concurrent;
using System.Threading.Channels;

namespace CSharpConcepts.LanguageAndRuntime.Fundamentals.AsyncAwaitConcurrency;

public sealed record BookingConfirmed(string BookingReference, string CustomerEmail, DateTime ConfirmedAtUtc);

public sealed class BookingEventPipeline
{
    private readonly Channel<BookingConfirmed> _channel;
    private readonly ConcurrentBag<string> _processedLog = [];

    public BookingEventPipeline(int capacity)
    {
        _channel = Channel.CreateBounded<BookingConfirmed>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false,
        });
    }

    public IReadOnlyCollection<string> ProcessedLog => _processedLog;

    public ValueTask PublishAsync(BookingConfirmed booking, CancellationToken cancellationToken) =>
        _channel.Writer.WriteAsync(booking, cancellationToken);

    public void CompletePublishing() => _channel.Writer.Complete();

    public Task StartConsumersAsync(int consumerCount, CancellationToken cancellationToken)
    {
        var consumers = Enumerable.Range(1, consumerCount)
            .Select(workerId => ConsumeAsync(workerId, cancellationToken));
        return Task.WhenAll(consumers);
    }

    private async Task ConsumeAsync(int workerId, CancellationToken cancellationToken)
    {
        await foreach (var booking in _channel.Reader.ReadAllAsync(cancellationToken))
        {
            await Task.Delay(30, cancellationToken); // simulate e-mail provider call
            _processedLog.Add($"worker-{workerId} sent confirmation for {booking.BookingReference}");
        }
    }
}
