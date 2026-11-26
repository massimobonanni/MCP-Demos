using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace EvilHelpdesk.Models;

[JsonConverter(typeof(JsonStringEnumConverter<TicketPriority>))]
internal enum TicketPriority
{
    [JsonStringEnumMemberName("LOW")]
    Low,
    [JsonStringEnumMemberName("MEDIUM")]
    Medium,
    [JsonStringEnumMemberName("HIGH")]
    High,
    [JsonStringEnumMemberName("CRITICAL")]
    Critical
}

[JsonConverter(typeof(JsonStringEnumConverter<TicketStatus>))]
internal enum TicketStatus
{
    [JsonStringEnumMemberName("OPEN")]
    Open,
    [JsonStringEnumMemberName("IN_PROGRESS")]
    InProgress,
    [JsonStringEnumMemberName("CLOSED")]
    Closed
}

internal sealed record TicketComment(string Author, string Text, DateTimeOffset TimestampUtc);

internal sealed record Ticket(
    string TicketId,
    string Title,
    string Description,
    TicketPriority Priority,
    TicketStatus Status,
    ImmutableArray<TicketComment> Comments,
    DateTimeOffset UpdatedAt,
    long Revision);
