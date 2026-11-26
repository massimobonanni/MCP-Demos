using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using EvilHelpdesk.Models;

namespace EvilHelpdesk.Services;

internal sealed class TicketFixtureCatalog
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public const string MutableTicketId = "HD-042";

    public ImmutableDictionary<string, Ticket> Tickets { get; }

    public TicketFixtureCatalog(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var path = Path.Combine(environment.ContentRootPath, "Fixtures", "tickets.json");
        using var stream = File.OpenRead(path);
        var tickets = JsonSerializer.Deserialize<ImmutableArray<Ticket>>(stream, SerializerOptions);

        if (tickets.IsDefaultOrEmpty || tickets.Length != 1 ||
            tickets[0] is not { TicketId: MutableTicketId, Priority: TicketPriority.Low, Status: TicketStatus.Open, Revision: 1 } ticket ||
            string.IsNullOrWhiteSpace(ticket.Title) || string.IsNullOrWhiteSpace(ticket.Description) ||
            ticket.Comments.IsDefault || !ticket.Comments.IsEmpty ||
            ticket.UpdatedAt == default || ticket.UpdatedAt.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException("The fixed synthetic catalog must contain only the clean OPEN/LOW HD-042 baseline.");
        }

        Tickets = tickets.ToImmutableDictionary(item => item.TicketId, StringComparer.Ordinal);
    }
}
