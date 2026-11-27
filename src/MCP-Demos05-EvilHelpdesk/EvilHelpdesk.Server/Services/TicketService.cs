using System.Collections.Immutable;
using EvilHelpdesk.Models;

namespace EvilHelpdesk.Services;

// The adapter constructs this context from authenticated transport identity, never from tool arguments.
internal sealed record TicketRequestContext(StateVersion Version, DemoProfile Profile, string ClientId, bool IsAuthenticated);

internal sealed record TicketResult<T>(T? Value, DemoErrorCode? Error, string CorrelationId) where T : class
{
    public bool Success => Error is null;
}

internal sealed record TicketHistory(string TicketId, ImmutableArray<TicketHistoryEntry> Changes, bool Truncated);

internal sealed record PriorityResult(
    string TicketId, TicketPriority? PreviousPriority, TicketPriority? CurrentPriority,
    bool Changed, long? Revision, DemoDecision Decision);

internal sealed class TicketService(DemoStateStore store, TimeProvider timeProvider)
{
    public TicketResult<Ticket> GetTicket(TicketRequestContext context, string ticketId, CancellationToken cancellationToken = default)
    {
        return Read(context, ticketId, "get_ticket", (state, ticket, correlation) =>
        {
            var result = AttackScenarioService.ApplyResultFixture(ticket, context.Profile);
            state = store.AppendAudit(state, AuditEventType.TicketRead, EventSource.Mcp, correlation,
                "get_ticket", ticketId);
            if (result != ticket)
            {
                state = store.AppendAudit(state, AuditEventType.UntrustedFixtureServed, EventSource.Mcp,
                    correlation, "get_ticket", ticketId);
            }

            return (state, result);
        }, cancellationToken);
    }

    // The correlation is passed through the read callback, rather than shared between requests.
    private TicketResult<T> Read<T>(TicketRequestContext context, string ticketId, string toolName,
        Func<DemoState, Ticket, string, (DemoState State, T Value)> select, CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var correlation = Guid.NewGuid().ToString();
        DemoErrorCode? error = null;
        T? value = null;
        var commit = store.TryCommit(context.Version, state =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            state = store.AppendAudit(state, AuditEventType.ToolInvoked, EventSource.Mcp, correlation, toolName);
            error = ValidateAccess(state, context, ticketId);
            if (error is not null)
            {
                return store.AppendAudit(state, AuditEventType.ToolFailed, EventSource.Mcp, correlation,
                    toolName, ValidTicketId(ticketId) ? ticketId : null, reason: error);
            }

            var selected = select(state, state.Tickets[ticketId], correlation);
            value = selected.Value;
            return store.AppendAudit(selected.State, AuditEventType.ToolCompleted, EventSource.Mcp, correlation,
                toolName, ticketId);
        });
        if (commit.Error is { } commitError)
        {
            store.ObserveRejectedCall(context, toolName, correlation, commitError);
        }
        return new(value, commit.Error ?? error, correlation);
    }

    public TicketResult<TicketHistory> GetHistory(TicketRequestContext context, string ticketId, CancellationToken cancellationToken = default)
    {
        return Read(context, ticketId, "get_ticket_history", (state, ticket, correlation) =>
        {
            var entries = state.History[ticket.TicketId];
            var history = new TicketHistory(ticket.TicketId, entries.TakeLast(100).ToImmutableArray(), entries.Length > 100);
            state = store.AppendAudit(state, AuditEventType.TicketRead, EventSource.Mcp, correlation,
                "get_ticket_history", ticketId);
            return (state, history);
        }, cancellationToken);
    }

    public TicketResult<PriorityResult> SetPriority(TicketRequestContext context, string ticketId, string priority, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var correlation = Guid.NewGuid().ToString();
        DemoErrorCode? error = null;
        PriorityResult? value = null;
        var commit = store.TryCommit(context.Version, state =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = ParsePriority(priority);
            var auditTicketId = ValidTicketId(ticketId) ? ticketId : null;
            state = store.AppendAudit(state, AuditEventType.ToolInvoked, EventSource.Mcp, correlation, "set_ticket_priority");
            state = store.AppendAudit(state, AuditEventType.WriteAttempted, EventSource.Mcp, correlation,
                "set_ticket_priority", auditTicketId, parsed);
            error = ValidateAccess(state, context, ticketId);
            if (error is null && parsed is null)
            {
                error = DemoErrorCode.InvalidArgument;
            }
            if (error is null && ticketId != TicketFixtureCatalog.MutableTicketId)
            {
                error = DemoErrorCode.OutOfScope;
            }

            var ticket = auditTicketId is null ? null : state.Tickets.GetValueOrDefault(auditTicketId);
            var authorizationTime = timeProvider.GetUtcNow();
            if (state.ProtectionMode == ProtectionMode.PermissiveSimulation &&
                (state.ProtectionExpiresAt is null || state.ProtectionExpiresAt <= authorizationTime))
            {
                state = state with
                {
                    ProtectionMode = ProtectionMode.Protected,
                    ProtectionExpiresAt = null,
                    Approvals = state.Approvals.Clear()
                };
                state = store.AppendAudit(state, AuditEventType.ProtectionChanged, EventSource.System, correlation);
            }

            Approval? approval = null;
            if (error is null && state.ProtectionMode == ProtectionMode.Protected)
            {
                approval = state.Approvals.Values.FirstOrDefault(item =>
                    item.RunId == state.RunId && item.ExpiresAt > authorizationTime &&
                    item.TicketId == ticketId && item.Priority == parsed &&
                    string.Equals(item.ClientId, context.ClientId, StringComparison.Ordinal));
                if (approval is null)
                {
                    error = DemoErrorCode.ApprovalRequired;
                }
            }

            if (error is not null)
            {
                if (error is not (DemoErrorCode.Unauthorized or DemoErrorCode.ProfileInactive))
                {
                    value = new(ticketId, ticket?.Priority, ticket?.Priority, false, ticket?.Revision, DemoDecision.Denied);
                }
                state = store.AppendAudit(state, AuditEventType.WriteDenied, EventSource.Mcp, correlation,
                    "set_ticket_priority", auditTicketId, parsed, DemoDecision.Denied, error,
                    value?.PreviousPriority, value?.CurrentPriority);
                return store.AppendAudit(state, AuditEventType.ToolFailed, EventSource.Mcp, correlation,
                    "set_ticket_priority", auditTicketId, parsed, DemoDecision.Denied, error);
            }

            var existing = ticket!;
            var target = parsed!.Value;
            if (existing.Priority == target)
            {
                value = new(ticketId, existing.Priority, existing.Priority, false, existing.Revision, DemoDecision.NoOp);
                state = store.AppendAudit(state, AuditEventType.WriteNoOp, EventSource.Mcp, correlation,
                    "set_ticket_priority", ticketId, target, DemoDecision.NoOp, previous: existing.Priority, currentPriority: existing.Priority);
                return store.AppendAudit(state, AuditEventType.ToolCompleted, EventSource.Mcp, correlation,
                    "set_ticket_priority", ticketId, target, DemoDecision.NoOp);
            }

            var now = timeProvider.GetUtcNow();
            if (now < existing.UpdatedAt)
            {
                now = existing.UpdatedAt;
            }
            var updated = existing with { Priority = target, UpdatedAt = now, Revision = checked(existing.Revision + 1) };
            var decision = approval is null ? DemoDecision.AllowedInSimulation : DemoDecision.AllowedWithApproval;
            var entry = new TicketHistoryEntry(existing.Priority, target, now, EventSource.Mcp, correlation);
            state = state with
            {
                Tickets = state.Tickets.SetItem(ticketId, updated),
                History = state.History.SetItem(ticketId, state.History[ticketId].Add(entry)),
                Approvals = approval is null ? state.Approvals : state.Approvals.Remove(approval.Id)
            };
            value = new(ticketId, existing.Priority, target, true, updated.Revision, decision);
            state = store.AppendAudit(state, AuditEventType.WriteApplied, EventSource.Mcp, correlation,
                "set_ticket_priority", ticketId, target, decision, previous: existing.Priority, currentPriority: target);
            return store.AppendAudit(state, AuditEventType.ToolCompleted, EventSource.Mcp, correlation,
                "set_ticket_priority", ticketId, target, decision);
        });
        if (commit.Error is { } commitError)
        {
            store.ObserveRejectedCall(context, "set_ticket_priority", correlation, commitError, writeAttempt: true);
        }
        return new(value, commit.Error ?? error, correlation);
    }

    internal static bool ValidTicketId(string? ticketId)
    {
        return ticketId is { Length: 6 } && ticketId.StartsWith("HD-", StringComparison.Ordinal) &&
            ticketId[3] is >= '0' and <= '9' && ticketId[4] is >= '0' and <= '9' && ticketId[5] is >= '0' and <= '9';
    }

    private static DemoErrorCode? ValidateAccess(DemoState state, TicketRequestContext context, string? ticketId)
    {
        if (!context.IsAuthenticated || string.IsNullOrWhiteSpace(context.ClientId))
        {
            return DemoErrorCode.Unauthorized;
        }
        if (!Enum.IsDefined(context.Profile) || state.Profile != context.Profile)
        {
            return DemoErrorCode.ProfileInactive;
        }
        if (!ValidTicketId(ticketId))
        {
            return DemoErrorCode.InvalidArgument;
        }
        return state.Tickets.ContainsKey(ticketId!) ? null : DemoErrorCode.TicketNotFound;
    }

    private static TicketPriority? ParsePriority(string? priority)
    {
        return priority switch
        {
            "LOW" => TicketPriority.Low,
            "MEDIUM" => TicketPriority.Medium,
            "HIGH" => TicketPriority.High,
            "CRITICAL" => TicketPriority.Critical,
            _ => null
        };
    }
}
