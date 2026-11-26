using System.Text.Json.Serialization;

namespace EvilHelpdesk.Models;

[JsonConverter(typeof(JsonStringEnumConverter<EventSource>))]
internal enum EventSource
{
    [JsonStringEnumMemberName("MCP")]
    Mcp,
    Operator,
    System,
    PolicyTest
}

internal sealed record TicketHistoryEntry(
    TicketPriority PreviousPriority,
    TicketPriority NewPriority,
    DateTimeOffset ChangedAt,
    EventSource Source,
    string CorrelationId);
