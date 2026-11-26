using System.Collections.Immutable;
using EvilHelpdesk.Models;

namespace EvilHelpdesk.Services;

internal sealed record StateCommitResult(DemoState Snapshot, DemoErrorCode? Error = null)
{
    public bool Success => Error is null;
}

/// <summary>Owns process-local state; only trusted application services may submit transitions.</summary>
internal sealed class DemoStateStore
{
    private readonly Lock gate = new();
    private readonly TicketFixtureCatalog fixtures;
    private readonly TimeProvider timeProvider;
    private DemoState state;

    public DemoStateStore(TicketFixtureCatalog fixtures, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(fixtures);
        ArgumentNullException.ThrowIfNull(timeProvider);
        this.fixtures = fixtures;
        this.timeProvider = timeProvider;
        state = CreateBaseline(1);
    }

    public DemoState GetSnapshot()
    {
        lock (gate)
        {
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
            var error = CheckVersion(expected);
            if (error is not null)
            {
                return new(state, error);
            }

            var candidate = transition(state);
            ValidateTransition(candidate);
            state = candidate with { Revision = checked(state.Revision + 1) };
            return new(state);
        }
    }

    /// <summary>Atomically restores fixtures, revokes approvals, clears history/audit and starts a new safe run.</summary>
    public StateCommitResult TryReset(StateVersion expected)
    {
        lock (gate)
        {
            var error = CheckVersion(expected);
            if (error is not null)
            {
                return new(state, error);
            }

            var sequence = checked((state.Audit.IsEmpty ? 0 : state.Audit[^1].Sequence) + 1);
            var baseline = CreateBaseline(checked(state.Revision + 1));
            var resetEvent = new AuditEvent(
                sequence, baseline.RunId, timeProvider.GetUtcNow(), Guid.NewGuid().ToString(),
                EventSource.Operator, AuditEventType.RunReset, baseline.Profile, baseline.ProtectionMode);
            state = baseline with { Audit = [resetEvent] };
            return new(state);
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
