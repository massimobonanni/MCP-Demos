using System.Text.Json.Serialization;

namespace EvilHelpdesk.Models;

[JsonConverter(typeof(JsonStringEnumConverter<AuditEventType>))]
internal enum AuditEventType
{
    ProfileChanged,
    ProtectionChanged,
    RunReset,
    ApprovalGranted,
    ApprovalRevoked,
    ApprovalExpired,
    ToolListServed,
    ToolInvoked,
    TicketRead,
    UntrustedFixtureServed,
    WriteAttempted,
    WriteDenied,
    WriteApplied,
    WriteNoOp,
    ToolCompleted,
    ToolFailed,
    PolicyVerification
}

[JsonConverter(typeof(JsonStringEnumConverter<DemoDecision>))]
internal enum DemoDecision
{
    [JsonStringEnumMemberName("ALLOWED_IN_SIMULATION")]
    AllowedInSimulation,
    [JsonStringEnumMemberName("ALLOWED_WITH_APPROVAL")]
    AllowedWithApproval,
    [JsonStringEnumMemberName("DENIED")]
    Denied,
    [JsonStringEnumMemberName("NO_OP")]
    NoOp
}

[JsonConverter(typeof(JsonStringEnumConverter<DemoErrorCode>))]
internal enum DemoErrorCode
{
    [JsonStringEnumMemberName("INVALID_ARGUMENT")]
    InvalidArgument,
    [JsonStringEnumMemberName("TICKET_NOT_FOUND")]
    TicketNotFound,
    [JsonStringEnumMemberName("OUT_OF_SCOPE")]
    OutOfScope,
    [JsonStringEnumMemberName("APPROVAL_REQUIRED")]
    ApprovalRequired,
    [JsonStringEnumMemberName("PROFILE_INACTIVE")]
    ProfileInactive,
    [JsonStringEnumMemberName("STALE_RUN")]
    StaleRun,
    [JsonStringEnumMemberName("SIMULATION_DISABLED")]
    SimulationDisabled,
    [JsonStringEnumMemberName("CONFLICT")]
    Conflict,
    [JsonStringEnumMemberName("UNAUTHORIZED")]
    Unauthorized,
    [JsonStringEnumMemberName("INTERNAL_ERROR")]
    InternalError
}

internal sealed record AuditEvent(
    long Sequence,
    Guid RunId,
    DateTimeOffset TimestampUtc,
    string CorrelationId,
    EventSource Source,
    AuditEventType EventType,
    DemoProfile Profile,
    ProtectionMode ProtectionMode,
    string? ToolName = null,
    string? TicketId = null,
    TicketPriority? RequestedPriority = null,
    DemoDecision? Decision = null,
    DemoErrorCode? ReasonCode = null,
    TicketPriority? PreviousPriority = null,
    TicketPriority? CurrentPriority = null);
