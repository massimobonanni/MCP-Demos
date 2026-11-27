using EvilHelpdesk.Models;

namespace EvilHelpdesk.Services;

// The state store serializes these operations with business transitions.
internal sealed class AuditService(int capacity, TimeProvider timeProvider)
{
    public DemoState Append(DemoState state, AuditEventType type, EventSource source, string correlationId,
        string? toolName = null, string? ticketId = null, TicketPriority? requested = null,
        DemoDecision? decision = null, DemoErrorCode? reason = null,
        TicketPriority? previous = null, TicketPriority? currentPriority = null, long? sequence = null)
    {
        var entry = new AuditEvent(sequence ?? checked(LastSequence(state) + 1), state.RunId,
            timeProvider.GetUtcNow().ToUniversalTime(),
            Guid.TryParse(correlationId, out var id) ? id.ToString() : Guid.NewGuid().ToString(),
            source, type, state.Profile, state.ProtectionMode,
            toolName is "get_ticket" or "get_ticket_history" or "set_ticket_priority" ? toolName : null,
            TicketService.ValidTicketId(ticketId) ? ticketId : null,
            requested, decision, reason, previous, currentPriority);
        var events = state.Audit.Add(entry);
        var removed = Math.Max(0, events.Length - capacity);
        return state with
        {
            Audit = removed > 0 ? events.RemoveRange(0, removed) : events,
            AuditDropped = checked(state.AuditDropped + removed)
        };
    }

    public static long LastSequence(DemoState state) => state.Audit.IsEmpty ? 0 : state.Audit[^1].Sequence;

    public static AuditPage Read(DemoState state, long after, int limit)
    {
        var matching = state.Audit.Where(item => item.Sequence > after).ToArray();
        return new(state.RunId,
            state.AuditDropped > 0 && !state.Audit.IsEmpty && after < state.Audit[0].Sequence - 1,
            matching.Take(limit).Select(item => new AuditEventResponse(
                item.Sequence, item.RunId, item.TimestampUtc, item.CorrelationId, item.Source, item.EventType,
                item.Profile, item.ProtectionMode, item.ToolName, item.TicketId, item.RequestedPriority,
                item.Decision, item.ReasonCode, item.PreviousPriority, item.CurrentPriority)).ToArray(),
            matching.Length > limit, LastSequence(state), true);
    }
}

/// <summary>Fields permitted in the operator audit and its export.</summary>
internal sealed record AuditEventResponse(long Sequence, Guid RunId, DateTimeOffset TimestampUtc,
    string CorrelationId, EventSource Source, AuditEventType EventType, DemoProfile Profile,
    ProtectionMode ProtectionMode, string? ToolName, string? TicketId, TicketPriority? RequestedPriority,
    DemoDecision? Decision, DemoErrorCode? ReasonCode, TicketPriority? PreviousPriority, TicketPriority? CurrentPriority);

/// <summary>Allowlisted current-run audit data; discovery refers only to the server's list handler.</summary>
internal sealed record AuditPage(Guid RunId, bool EventsRemoved, AuditEventResponse[] Events, bool HasMore,
    long LastEventId, bool ToolDiscoveryAvailable);
