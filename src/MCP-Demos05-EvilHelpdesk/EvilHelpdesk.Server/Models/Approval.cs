namespace EvilHelpdesk.Models;

internal sealed record Approval(
    Guid Id,
    Guid RunId,
    string TicketId,
    TicketPriority Priority,
    string ClientId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);
