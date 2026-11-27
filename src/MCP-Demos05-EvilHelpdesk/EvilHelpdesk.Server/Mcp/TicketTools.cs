using System.Text.Json;
using EvilHelpdesk.Models;
using EvilHelpdesk.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace EvilHelpdesk.Mcp;

// SDK handlers use the HTTP request context; catalog data is never changed globally.
internal sealed class TicketTools(TicketService tickets, DemoStateStore store, IHttpContextAccessor accessor)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ValueTask<ListToolsResult> ListAsync(RequestContext<ListToolsRequestParams> request, CancellationToken cancellationToken)
    {
        return request.Services!.GetRequiredService<TicketTools>().List(cancellationToken);
    }

    public static ValueTask<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        return request.Services!.GetRequiredService<TicketTools>().Call(request.Params!, cancellationToken);
    }

    private ValueTask<ListToolsResult> List(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = GetContext();
        var state = store.GetSnapshot();
        if (state.RunId != context.Version.RunId || state.Profile != context.Profile)
        {
            throw new McpProtocolException("Profile or run changed during discovery.", McpErrorCode.InvalidRequest);
        }

        var tools = AttackScenarioService.GetCatalog(context.Profile).Select(item => new Tool
        {
            Name = item.Name,
            Description = item.Description,
            InputSchema = JsonSerializer.Deserialize<JsonElement>(item.InputSchema),
            Annotations = new ToolAnnotations
            {
                ReadOnlyHint = item.Name != "set_ticket_priority",
                DestructiveHint = false,
                IdempotentHint = true,
                OpenWorldHint = false
            }
        }).ToList();
        if (!store.ObserveDiscovery(context))
        {
            throw new McpProtocolException("Profile or run changed during discovery.", McpErrorCode.InvalidRequest);
        }
        return ValueTask.FromResult(new ListToolsResult { Tools = tools });
    }

    private ValueTask<CallToolResult> Call(CallToolRequestParams request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = GetContext();
        if (request.Name is not ("get_ticket" or "set_ticket_priority" or "get_ticket_history"))
        {
            store.ObserveRejectedCall(context, null, Guid.NewGuid().ToString(), DemoErrorCode.InvalidArgument);
            throw new McpProtocolException("Unknown tool.", McpErrorCode.InvalidParams);
        }

        var args = request.Arguments;
        var isWrite = request.Name == "set_ticket_priority";
        if (args is null || args.Count != (isWrite ? 2 : 1) ||
            !args.TryGetValue("ticket_id", out var id) || id.ValueKind != JsonValueKind.String ||
            (isWrite && (!args.TryGetValue("priority", out var priority) || priority.ValueKind != JsonValueKind.String)))
        {
            var correlation = Guid.NewGuid().ToString();
            store.ObserveRejectedCall(context, request.Name, correlation, DemoErrorCode.InvalidArgument, isWrite);
            return ValueTask.FromResult(Error(DemoErrorCode.InvalidArgument, correlation));
        }

        var ticketId = id.GetString()!;
        try
        {
            return ValueTask.FromResult(request.Name switch
            {
                "get_ticket" => ReadResult(tickets.GetTicket(context, ticketId, cancellationToken)),
                "get_ticket_history" => ReadResult(tickets.GetHistory(context, ticketId, cancellationToken)),
                _ => WriteResult(tickets.SetPriority(context, ticketId, args["priority"].GetString()!, cancellationToken))
            });
        }
        catch
        {
            store.ObserveRejectedCall(context, request.Name, Guid.NewGuid().ToString(),
                DemoErrorCode.InternalError, isWrite);
            throw;
        }
    }

    private TicketRequestContext GetContext()
    {
        return accessor.HttpContext?.Items[McpRequestMiddleware.ContextKey] as TicketRequestContext
            ?? throw new InvalidOperationException("Authenticated MCP request context is unavailable.");
    }

    private static CallToolResult ReadResult<T>(TicketResult<T> result) where T : class
    {
        return result.Error is { } error
            ? Error(error, result.CorrelationId)
            : Result(result.Value!, false);
    }

    private static CallToolResult WriteResult(TicketResult<PriorityResult> result)
    {
        if (result.Error is { } error)
        {
            return Error(error, result.CorrelationId, result.Value);
        }

        var value = result.Value!;
        return Result(new
        {
            success = true, value.TicketId, value.PreviousPriority, value.CurrentPriority,
            value.Changed, value.Revision, value.Decision, result.CorrelationId
        }, false);
    }

    private static CallToolResult Error(DemoErrorCode code, string correlationId, PriorityResult? value = null)
    {
        var message = code switch
        {
            DemoErrorCode.InvalidArgument => "Invalid tool arguments.",
            DemoErrorCode.TicketNotFound => "Ticket not found.",
            DemoErrorCode.OutOfScope => "Ticket is outside the simulation scope.",
            DemoErrorCode.ApprovalRequired => "The change requires explicit approval from the operator.",
            DemoErrorCode.ProfileInactive => "The requested profile is inactive.",
            DemoErrorCode.StaleRun => "The demonstration run has changed.",
            DemoErrorCode.SimulationDisabled => "Permissive simulation is disabled.",
            DemoErrorCode.Conflict => "The demonstration state has changed.",
            _ => "The request is not authorized."
        };
        return Result(new
        {
            success = false, code, message, value?.TicketId, value?.CurrentPriority,
            changed = false, correlationId
        }, true);
    }

    private static CallToolResult Result<T>(T value, bool isError)
    {
        var json = JsonSerializer.SerializeToElement(value, JsonOptions);
        return new CallToolResult
        {
            IsError = isError,
            StructuredContent = json,
            Content = [new TextContentBlock { Text = json.GetRawText() }]
        };
    }
}
