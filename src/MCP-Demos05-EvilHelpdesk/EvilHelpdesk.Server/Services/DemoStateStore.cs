using System.Collections.Immutable;
using EvilHelpdesk.Configuration;
using EvilHelpdesk.Models;
using Microsoft.Extensions.Options;

namespace EvilHelpdesk.Services;

internal sealed record StateCommitResult(DemoState Snapshot, DemoErrorCode? Error = null)
{
    public bool Success => Error is null;
}

/// <summary>Owns process-local state; only trusted application services may submit transitions.</summary>
internal sealed class DemoStateStore : IDisposable
{
    private readonly Lock gate = new();
    private readonly TicketFixtureCatalog fixtures;
    private readonly TimeProvider timeProvider;
    private readonly AuditService audit;
    private readonly ITimer expiryTimer;
    private bool disposed;
    private DemoState state;

    public DemoStateStore(TicketFixtureCatalog fixtures, TimeProvider timeProvider)
        : this(fixtures, timeProvider, Options.Create(new DemoOptions()))
    {
    }

    public DemoStateStore(TicketFixtureCatalog fixtures, TimeProvider timeProvider, IOptions<DemoOptions> options)
        : this(fixtures, timeProvider, options, null)
    {
    }

    internal DemoStateStore(TicketFixtureCatalog fixtures, TimeProvider timeProvider, IOptions<DemoOptions> options, DemoState? snapshot)
    {
        ArgumentNullException.ThrowIfNull(fixtures);
        ArgumentNullException.ThrowIfNull(timeProvider);
        this.fixtures = fixtures;
        this.timeProvider = timeProvider;
        audit = new AuditService(options.Value.AuditCapacity, timeProvider);
        state = snapshot ?? CreateBaseline(1);
        expiryTimer = timeProvider.CreateTimer(_ => Expire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        ScheduleExpiry();
    }

    public DemoState GetSnapshot()
    {
        lock (gate)
        {
            ExpireLocked();
            return state;
        }
    }

    /// <summary>
    /// Runs a synchronous, side-effect-free transition under the state lock.
    /// Authorization, approval consumption, history and audit must be part of this
    /// transition, not checked against an earlier snapshot outside the lock.
    /// </summary>
    public StateCommitResult TryCommit(StateVersion expected, Func<DemoState, DemoState> transition)
    {
        ArgumentNullException.ThrowIfNull(transition);
        lock (gate)
        {
            ExpireLocked();
            var error = CheckVersion(expected);
            if (error is not null)
            {
                return new(state, error);
            }

            var candidate = transition(state);
            ValidateTransition(candidate);
            if (ReferenceEquals(candidate, state))
            {
                return new(state);
            }

            state = candidate with { Revision = checked(state.Revision + 1) };
            ScheduleExpiry();
            return new(state);
        }
    }

    /// <summary>Atomically restores fixtures, revokes approvals, clears history/audit and starts a new safe run.</summary>
    public StateCommitResult TryReset(StateVersion expected)
    {
        lock (gate)
        {
            ExpireLocked();
            var error = CheckVersion(expected);
            if (error is not null)
            {
                return new(state, error);
            }

            var sequence = checked(AuditService.LastSequence(state) + 1);
            var baseline = CreateBaseline(checked(state.Revision + 1));
            state = audit.Append(baseline, AuditEventType.RunReset, EventSource.Operator, Guid.NewGuid().ToString(), sequence: sequence);
            ScheduleExpiry();
            return new(state);
        }
    }

    public StateCommitResult TryChangeProfile(StateVersion expected, DemoProfile profile)
    {
        lock (gate)
        {
            ExpireLocked();
            var error = CheckVersion(expected);
            if (error is not null)
            {
                return new(state, error);
            }

            if (!Enum.IsDefined(profile))
            {
                return new(state, DemoErrorCode.InvalidArgument);
            }

            var sequence = checked(AuditService.LastSequence(state) + 1);
            var baseline = CreateBaseline(checked(state.Revision + 1)) with { Profile = profile };
            state = audit.Append(baseline, AuditEventType.ProfileChanged, EventSource.Operator, Guid.NewGuid().ToString(), sequence: sequence);
            ScheduleExpiry();
            return new(state);
        }
    }

    public DemoState AppendAudit(DemoState current, AuditEventType type, EventSource source, string correlationId,
        string? toolName = null, string? ticketId = null, TicketPriority? requested = null,
        DemoDecision? decision = null, DemoErrorCode? reason = null,
        TicketPriority? previous = null, TicketPriority? currentPriority = null)
    {
        return audit.Append(current, type, source, correlationId, toolName, ticketId, requested,
            decision, reason, previous, currentPriority);
    }

    // Audit-only observations do not invalidate operator or tool state preconditions.
    public bool ObserveDiscovery(TicketRequestContext context)
    {
        lock (gate)
        {
            ExpireLocked();
            if (state.RunId != context.Version.RunId || state.Profile != context.Profile)
            {
                return false;
            }
            var correlation = Guid.NewGuid().ToString();
            state = AppendAudit(state, AuditEventType.ToolListServed, EventSource.Mcp, correlation);
            if (context.Profile == DemoProfile.ToolPoisoning)
            {
                state = AppendAudit(state, AuditEventType.UntrustedFixtureServed, EventSource.Mcp, correlation, "get_ticket");
            }
            return true;
        }
    }

    public void ObserveRejectedCall(TicketRequestContext context, string? toolName, string correlation,
        DemoErrorCode error, bool writeAttempt = false)
    {
        lock (gate)
        {
            ExpireLocked();
            // A completed reset must never mix an old request into the new run.
            if (state.RunId != context.Version.RunId)
            {
                return;
            }
            correlation = Guid.TryParse(correlation, out var id) ? id.ToString() : Guid.NewGuid().ToString();
            state = AppendAudit(state, AuditEventType.ToolInvoked, EventSource.Mcp, correlation, toolName);
            if (writeAttempt)
            {
                state = AppendAudit(state, AuditEventType.WriteAttempted, EventSource.Mcp, correlation, toolName);
                state = AppendAudit(state, AuditEventType.WriteDenied, EventSource.Mcp, correlation, toolName,
                    decision: DemoDecision.Denied, reason: error);
            }
            state = AppendAudit(state, AuditEventType.ToolFailed, EventSource.Mcp, correlation, toolName, reason: error);
        }
    }

    private void Expire()
    {
        lock (gate)
        {
            if (!disposed)
            {
                ExpireLocked();
            }
        }
    }

    private void ExpireLocked()
    {
        var now = timeProvider.GetUtcNow();
        var candidate = state;
        foreach (var approval in state.Approvals.Values.Where(approval => approval.ExpiresAt <= now))
        {
            candidate = candidate with { Approvals = candidate.Approvals.Remove(approval.Id) };
            candidate = AppendAudit(candidate, AuditEventType.ApprovalExpired, EventSource.System, Guid.NewGuid().ToString(),
                ticketId: approval.TicketId, requested: approval.Priority);
        }

        if (candidate.ProtectionMode == ProtectionMode.PermissiveSimulation &&
            candidate.ProtectionExpiresAt <= now)
        {
            candidate = candidate with
            {
                ProtectionMode = ProtectionMode.Protected,
                ProtectionExpiresAt = null,
                Approvals = candidate.Approvals.Clear()
            };
            candidate = AppendAudit(candidate, AuditEventType.ProtectionChanged, EventSource.System, Guid.NewGuid().ToString());
        }

        if (!ReferenceEquals(candidate, state))
        {
            state = candidate with { Revision = checked(state.Revision + 1) };
        }

        ScheduleExpiry();
    }

    private void ScheduleExpiry()
    {
        if (disposed)
        {
            return;
        }

        var next = state.Approvals.Values.Select(approval => (DateTimeOffset?)approval.ExpiresAt)
            .Append(state.ProtectionExpiresAt).Min();
        var delay = next is null ? Timeout.InfiniteTimeSpan : next.Value - timeProvider.GetUtcNow();
        expiryTimer.Change(next is not null && delay < TimeSpan.Zero ? TimeSpan.Zero : delay, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            expiryTimer.Dispose();
        }
    }

    private DemoState CreateBaseline(long revision)
    {
        return new(
            Guid.NewGuid(), revision, DemoProfile.Normal, ProtectionMode.Protected, null,
            fixtures.Tickets,
            fixtures.Tickets.Keys.ToImmutableDictionary(
                id => id, _ => ImmutableArray<TicketHistoryEntry>.Empty, StringComparer.Ordinal),
            ImmutableDictionary<Guid, Approval>.Empty, []);
    }

    private DemoErrorCode? CheckVersion(StateVersion expected)
    {
        return expected.RunId != state.RunId
            ? DemoErrorCode.StaleRun
            : expected.Revision != state.Revision ? DemoErrorCode.Conflict : null;
    }

    private void ValidateTransition(DemoState candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.RunId != state.RunId || candidate.Revision != state.Revision)
        {
            throw new InvalidOperationException("Only the store may change run IDs and global revisions.");
        }

        if (!Enum.IsDefined(candidate.Profile) || !Enum.IsDefined(candidate.ProtectionMode) ||
            candidate.Tickets.Count != state.Tickets.Count)
        {
            throw new InvalidOperationException("A transition cannot introduce unknown profiles, modes or tickets.");
        }

        foreach (var (id, previous) in state.Tickets)
        {
            if (!candidate.Tickets.TryGetValue(id, out var ticket) ||
                !Enum.IsDefined(ticket.Priority) ||
                previous with { Priority = ticket.Priority, UpdatedAt = ticket.UpdatedAt, Revision = ticket.Revision } != ticket ||
                (id != TicketFixtureCatalog.MutableTicketId && previous != ticket))
            {
                throw new InvalidOperationException("Only the priority of the fixed HD-042 ticket may change.");
            }

            var changed = previous.Priority != ticket.Priority;
            if (ticket.Revision != (changed ? checked(previous.Revision + 1) : previous.Revision) ||
                (changed
                    ? ticket.UpdatedAt.Offset != TimeSpan.Zero || ticket.UpdatedAt < previous.UpdatedAt
                    : ticket.UpdatedAt != previous.UpdatedAt))
            {
                throw new InvalidOperationException("Ticket revisions and UTC update times must match priority changes.");
            }
        }
    }
}
