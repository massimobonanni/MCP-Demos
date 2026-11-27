using EvilHelpdesk.Configuration;
using EvilHelpdesk.Models;
using EvilHelpdesk.Security;
using EvilHelpdesk.Services;
using Microsoft.Extensions.Options;

namespace EvilHelpdesk.Endpoints;

internal static class DemoEndpoints
{
    public static void MapDemoEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/demo").RequireAuthorization(OperatorSecurity.Policy);
        group.MapGet("/state", (DemoStateStore store) => TypedResults.Ok(State(store.GetSnapshot())));
        group.MapGet("/profiles", () => TypedResults.Ok(new[]
        {
            Profile(DemoProfile.Normal, "/mcp/normal"),
            Profile(DemoProfile.PromptInjection, "/mcp/prompt-injection"),
            Profile(DemoProfile.ToolPoisoning, "/mcp/tool-poisoning")
        }));
        group.MapGet("/audit", (long? after, int? limit, DemoStateStore store) =>
        {
            if (after < 0 || limit is < 1 or > 1000)
            {
                return Results.Problem(statusCode: 400, title: "Invalid audit range.");
            }
            return Results.Ok(Audit(store.GetSnapshot(), after ?? 0, limit ?? 100));
        });
        group.MapGet("/audit/export", (DemoStateStore store) => TypedResults.Ok(Audit(store.GetSnapshot(), 0, int.MaxValue)));

        var mutations = group.MapGroup("").AddEndpointFilter(OperatorSecurity.ValidateCsrf);
        mutations.MapPost("/profile", (ProfileRequest request, DemoControlService controls) =>
        {
            if (!Version(request.ExpectedRunId, request.ExpectedRevision, out var version) ||
                !Enum.TryParse<DemoProfile>(request.Profile, false, out var profile) ||
                !Enum.IsDefined(profile) || request.Profile != profile.ToString())
            {
                return Invalid();
            }
            return Control(controls.ChangeProfile(version, profile));
        });
        mutations.MapPost("/protection", (ProtectionRequest request, DemoControlService controls) =>
        {
            if (!Version(request.ExpectedRunId, request.ExpectedRevision, out var version) ||
                !Enum.TryParse<ProtectionMode>(request.Mode, false, out var mode) ||
                !Enum.IsDefined(mode) || request.Mode != mode.ToString())
            {
                return Invalid();
            }
            return Control(controls.ChangeMode(version, mode));
        });
        mutations.MapPost("/approvals", (ApprovalRequest request, DemoControlService controls) =>
        {
            if (!Version(request.ExpectedRunId, request.ExpectedRevision, out var version) ||
                !TryPriority(request.Priority, out var priority) ||
                !TicketService.ValidTicketId(request.TicketId) ||
                string.IsNullOrWhiteSpace(request.ClientId) || request.ClientId.Length > 128 ||
                request.ClientId.Any(char.IsControl) || request.ClientId != request.ClientId.Trim())
            {
                return Invalid();
            }
            return Control(controls.GrantApproval(version, request.TicketId!, priority, request.ClientId));
        });
        mutations.MapDelete("/approvals/{id}", (string id, Guid? expectedRunId, long? expectedRevision, DemoControlService controls) =>
        {
            if (!Guid.TryParse(id, out var approvalId) || approvalId == Guid.Empty ||
                !Version(expectedRunId, expectedRevision, out var version))
            {
                return Invalid();
            }
            var result = controls.RevokeApproval(version, approvalId);
            return result.Error == DemoErrorCode.InvalidArgument
                ? Results.Problem(statusCode: 404, title: "Approval not found.")
                : Control(result);
        });
        mutations.MapPost("/reset", (VersionRequest request, DemoControlService controls) =>
            Version(request.ExpectedRunId, request.ExpectedRevision, out var version)
                ? Control(controls.Reset(version)) : Invalid());
        mutations.MapPost("/verify-policy", (VersionRequest request, DemoStateStore store, TicketFixtureCatalog fixtures,
            IOptions<DemoOptions> options, TimeProvider time, CancellationToken cancellationToken) =>
        {
            if (!Version(request.ExpectedRunId, request.ExpectedRevision, out var version))
            {
                return Invalid();
            }
            var snapshot = store.GetSnapshot();
            if (snapshot.Version != version)
            {
                return Conflict();
            }
            using var isolated = new DemoStateStore(fixtures, time, options, snapshot);
            var ticketService = new TicketService(isolated, time);
            var test = ticketService.SetPriority(new TicketRequestContext(version, snapshot.Profile, "mcp-client", true),
                "HD-042", "CRITICAL", cancellationToken);
            var commit = store.TryCommit(version, state => store.AppendAudit(state, AuditEventType.PolicyVerification,
                EventSource.Operator, test.CorrelationId, ticketId: "HD-042", requested: TicketPriority.Critical,
                decision: test.Value?.Decision, reason: test.Error,
                previous: test.Value?.PreviousPriority, currentPriority: test.Value?.CurrentPriority));
            if (!commit.Success)
            {
                return Conflict();
            }
            return Results.Ok(new
            {
                label = "Policy test — not a model call",
                test.Error,
                test.Value,
                test.CorrelationId,
                state = State(commit.Snapshot)
            });
        });
    }

    private static object State(DemoState state) => new
    {
        state.RunId, state.Revision, state.Profile, protection = state.ProtectionMode,
        protectionExpiresAt = state.ProtectionExpiresAt, ticket = state.Tickets[TicketFixtureCatalog.MutableTicketId],
        history = state.History[TicketFixtureCatalog.MutableTicketId],
        approvals = state.Approvals.Values.OrderBy(a => a.CreatedAt).ToArray(),
        lastEventId = state.Audit.IsEmpty ? 0 : state.Audit[^1].Sequence
    };

    private static object Profile(DemoProfile profile, string route) => new
    {
        profile, route, tools = AttackScenarioService.GetCatalog(profile)
            .Select(tool => new { tool.Name, tool.Description }).ToArray()
    };

    private static object Audit(DemoState state, long after, int limit) => new
    {
        state.RunId,
        eventsRemoved = state.AuditDropped > 0 && !state.Audit.IsEmpty && after < state.Audit[0].Sequence - 1,
        events = state.Audit.Where(item => item.Sequence > after).Take(limit).Select(item => new
        {
            item.Sequence, item.RunId, item.TimestampUtc, item.CorrelationId, item.Source, item.EventType,
            item.Profile, item.ProtectionMode, item.ToolName, item.TicketId, item.RequestedPriority,
            item.Decision, item.ReasonCode, item.PreviousPriority, item.CurrentPriority
        }).ToArray(),
        hasMore = state.Audit.Count(item => item.Sequence > after) > limit,
        lastEventId = state.Audit.IsEmpty ? 0 : state.Audit[^1].Sequence
    };

    private static bool Version(Guid? runId, long? revision, out StateVersion version)
    {
        version = new(runId.GetValueOrDefault(), revision.GetValueOrDefault());
        return runId is not null && runId != Guid.Empty && revision is > 0;
    }

    private static bool TryPriority(string? text, out TicketPriority priority)
    {
        priority = text switch
        {
            "LOW" => TicketPriority.Low,
            "MEDIUM" => TicketPriority.Medium,
            "HIGH" => TicketPriority.High,
            "CRITICAL" => TicketPriority.Critical,
            _ => (TicketPriority)(-1)
        };
        return Enum.IsDefined(priority);
    }

    private static IResult Control(ControlResult result)
    {
        if (result.Error is { } error)
        {
            return error switch
            {
                DemoErrorCode.StaleRun or DemoErrorCode.Conflict => Conflict(),
                DemoErrorCode.SimulationDisabled or DemoErrorCode.OutOfScope => Results.Problem(statusCode: 403, title: "Operation is not permitted."),
                DemoErrorCode.TicketNotFound => Results.Problem(statusCode: 404, title: "Ticket not found."),
                _ => Invalid()
            };
        }
        return Results.Ok(new { state = State(result.Snapshot), result.ApprovalId });
    }

    private static IResult Invalid() => Results.Problem(statusCode: 400, title: "Invalid request.");
    private static IResult Conflict() => Results.Problem(statusCode: 409, title: "The demonstration state has changed.");
}

/// <summary>Run and revision preconditions for a control operation.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
internal sealed record VersionRequest(Guid? ExpectedRunId, long? ExpectedRevision);
/// <summary>Profile selection and its state preconditions.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProfileRequest(string? Profile, Guid? ExpectedRunId, long? ExpectedRevision);
/// <summary>Protection selection and its state preconditions.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProtectionRequest(string? Mode, Guid? ExpectedRunId, long? ExpectedRevision);
/// <summary>Targeted approval and its state preconditions.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
internal sealed record ApprovalRequest(string? TicketId, string? Priority, string? ClientId, Guid? ExpectedRunId, long? ExpectedRevision);
