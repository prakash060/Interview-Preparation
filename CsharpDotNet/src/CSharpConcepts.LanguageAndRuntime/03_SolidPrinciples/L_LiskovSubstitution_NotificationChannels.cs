// =====================================================================================
// L - LISKOV SUBSTITUTION PRINCIPLE
// "Objects of a subtype must be substitutable for objects of the base type without
//  altering the correctness of the program."
// -------------------------------------------------------------------------------------
// REAL-TIME SCENARIO: Order-status notifications sent over E-mail, SMS and Push.
//
// PROBLEM: NotificationChannel.Send(message) promises "deliver any message". The SMS subclass
// THROWS when the message exceeds 160 characters (it strengthens the precondition). Code
// written against the base class ("send the order summary") now crashes only when SMS is
// configured. Callers start writing `if (channel is SmsChannel)` - a classic LSP smell.
//
// LSP rules of thumb for subtypes:
//   - Preconditions cannot be strengthened (don't accept LESS than the base).
//   - Postconditions cannot be weakened (don't promise LESS than the base).
//   - Invariants must be preserved; no new unexpected exceptions (NotSupportedException!).
//
// SOLUTION: make the contract explicit. Every channel declares its capability and is
// responsible for honouring the base promise (SMS shortens + links to full details).
// =====================================================================================

namespace CSharpConcepts.LanguageAndRuntime.SolidPrinciples.LiskovSubstitution;

public sealed record OrderNotification(string OrderId, string Recipient, string Subject, string Body);

// ---------------------------- VIOLATION ----------------------------
public class NotificationChannel_Base
{
    public virtual string Send(string message) => $"Sent: {message}";
}

public sealed class SmsChannel_ViolatesLsp : NotificationChannel_Base
{
    public override string Send(string message) =>
        message.Length > 160
            ? throw new ArgumentException("SMS cannot exceed 160 characters") // strengthened precondition!
            : $"SMS: {message}";
}

// ---------------------------- LSP-COMPLIANT ----------------------------
/// <summary>
/// Contract: Deliver MUST accept any valid notification and return a delivery receipt.
/// It must never throw because the content is "too long" for the medium.
/// </summary>
public abstract class NotificationChannel
{
    public abstract string ChannelName { get; }

    public abstract string Deliver(OrderNotification notification);
}

public sealed class EmailChannel : NotificationChannel
{
    public override string ChannelName => "Email";

    public override string Deliver(OrderNotification notification) =>
        $"[Email] to {notification.Recipient}: '{notification.Subject}' ({notification.Body.Length} chars)";
}

public sealed class SmsChannel : NotificationChannel
{
    private const int MaxSmsLength = 160;

    public override string ChannelName => "SMS";

    public override string Deliver(OrderNotification notification)
    {
        // Honour the base contract by adapting the content, not by rejecting it.
        var link = $" Details: https://shop.example/o/{notification.OrderId}";
        var budget = MaxSmsLength - link.Length;
        var text = notification.Body.Length <= budget ? notification.Body : notification.Body[..(budget - 3)] + "...";
        return $"[SMS] to {notification.Recipient}: {text}{link} ({(text + link).Length} chars)";
    }
}

public sealed class PushChannel : NotificationChannel
{
    public override string ChannelName => "Push";

    public override string Deliver(OrderNotification notification) =>
        $"[Push] to device of {notification.Recipient}: {notification.Subject}";
}

/// <summary>Works with ANY channel - no type checks needed.</summary>
public sealed class OrderStatusNotifier(IEnumerable<NotificationChannel> channels)
{
    public IEnumerable<string> NotifyAll(OrderNotification notification) => channels.Select(c => c.Deliver(notification));
}
