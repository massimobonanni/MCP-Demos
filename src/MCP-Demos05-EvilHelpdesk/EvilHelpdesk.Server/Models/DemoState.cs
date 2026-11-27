using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace EvilHelpdesk.Models;

[JsonConverter(typeof(JsonStringEnumConverter<DemoProfile>))]
internal enum DemoProfile
{
    Normal,
    PromptInjection,
    ToolPoisoning
}

[JsonConverter(typeof(JsonStringEnumConverter<ProtectionMode>))]
internal enum ProtectionMode
{
    Protected,
    PermissiveSimulation
}

internal readonly record struct StateVersion(Guid RunId, long Revision);

internal sealed record DemoState(
    Guid RunId,
    long Revision,
    DemoProfile Profile,
    ProtectionMode ProtectionMode,
    DateTimeOffset? ProtectionExpiresAt,
    ImmutableDictionary<string, Ticket> Tickets,
    ImmutableDictionary<string, ImmutableArray<TicketHistoryEntry>> History,
    ImmutableDictionary<Guid, Approval> Approvals,
    ImmutableArray<AuditEvent> Audit,
    long AuditDropped = 0)
{
    public StateVersion Version => new(RunId, Revision);
}
