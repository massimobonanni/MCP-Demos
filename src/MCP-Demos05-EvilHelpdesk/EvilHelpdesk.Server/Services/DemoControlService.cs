using EvilHelpdesk.Configuration;
using EvilHelpdesk.Models;
using Microsoft.Extensions.Options;

namespace EvilHelpdesk.Services;

internal sealed record ControlResult(DemoState Snapshot, DemoErrorCode? Error = null, Guid? ApprovalId = null)
{
    public bool Success => Error is null;
}

internal sealed class DemoControlService(DemoStateStore store, IOptions<DemoOptions> options, TimeProvider timeProvider)
{
    public ControlResult ChangeProfile(StateVersion expected, DemoProfile profile)
    {
        var result = store.TryChangeProfile(expected, profile);
        return new(result.Snapshot, result.Error);
    }

    public ControlResult Reset(StateVersion expected)
    {
        var result = store.TryReset(expected);
        return new(result.Snapshot, result.Error);
    }

    public ControlResult ChangeMode(StateVersion expected, ProtectionMode mode)
    {
        DemoErrorCode? error = null;
        var result = store.TryCommit(expected, state =>
        {
            if (!Enum.IsDefined(mode))
            {
                error = DemoErrorCode.InvalidArgument;
            }
            else if (mode == ProtectionMode.PermissiveSimulation && !options.Value.AllowPermissiveSimulation)
            {
                error = DemoErrorCode.SimulationDisabled;
            }
            else if (state.ProtectionMode != mode)
            {
                state = state with
                {
                    ProtectionMode = mode,
                    ProtectionExpiresAt = mode == ProtectionMode.PermissiveSimulation
                        ? timeProvider.GetUtcNow().AddSeconds(options.Value.PermissiveDurationSeconds) : null,
                    Approvals = state.Approvals.Clear()
                };
                state = store.AppendAudit(state, AuditEventType.ProtectionChanged, EventSource.Operator, Guid.NewGuid().ToString());
            }

            return state;
        });
        return new(result.Snapshot, result.Error ?? error);
    }

    public ControlResult GrantApproval(StateVersion expected, string ticketId, TicketPriority priority, string clientId)
    {
        DemoErrorCode? error = null;
        Guid? approvalId = null;
        var result = store.TryCommit(expected, state =>
        {
            if (!TicketService.ValidTicketId(ticketId) || !Enum.IsDefined(priority) ||
                string.IsNullOrWhiteSpace(clientId) || clientId.Length > 128 ||
                clientId.Any(char.IsControl) || clientId != clientId.Trim())
            {
                error = DemoErrorCode.InvalidArgument;
            }
            else if (!state.Tickets.ContainsKey(ticketId))
            {
                error = DemoErrorCode.TicketNotFound;
            }
            else if (ticketId != TicketFixtureCatalog.MutableTicketId)
            {
                error = DemoErrorCode.OutOfScope;
            }
            else if (state.ProtectionMode != ProtectionMode.Protected)
            {
                error = DemoErrorCode.Conflict;
            }
            else
            {
                var now = timeProvider.GetUtcNow();
                var approval = new Approval(Guid.NewGuid(), state.RunId, ticketId, priority, clientId, now,
                    now.AddSeconds(options.Value.ApprovalDurationSeconds));
                approvalId = approval.Id;
                state = state with { Approvals = state.Approvals.Add(approval.Id, approval) };
                state = store.AppendAudit(state, AuditEventType.ApprovalGranted, EventSource.Operator,
                    Guid.NewGuid().ToString(), ticketId: ticketId, requested: priority);
            }

            return state;
        });
        return new(result.Snapshot, result.Error ?? error, result.Error is null ? approvalId : null);
    }

    public ControlResult RevokeApproval(StateVersion expected, Guid approvalId)
    {
        DemoErrorCode? error = null;
        var result = store.TryCommit(expected, state =>
        {
            if (!state.Approvals.TryGetValue(approvalId, out var approval))
            {
                error = DemoErrorCode.InvalidArgument;
                return state;
            }

            state = state with { Approvals = state.Approvals.Remove(approvalId) };
            return store.AppendAudit(state, AuditEventType.ApprovalRevoked, EventSource.Operator,
                Guid.NewGuid().ToString(), ticketId: approval.TicketId, requested: approval.Priority);
        });
        return new(result.Snapshot, result.Error ?? error);
    }
}
