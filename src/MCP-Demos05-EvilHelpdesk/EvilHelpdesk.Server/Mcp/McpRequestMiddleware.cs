using System.Net;
using System.Security.Cryptography;
using System.Text;
using EvilHelpdesk.Configuration;
using EvilHelpdesk.Models;
using EvilHelpdesk.Services;
using Microsoft.Extensions.Options;

namespace EvilHelpdesk.Mcp;

internal sealed class McpRequestMiddleware(RequestDelegate next)
{
    internal static readonly object ContextKey = new();

    public async Task InvokeAsync(HttpContext http, IOptions<DemoSecurityOptions> security, DemoStateStore store)
    {
        var profile = http.Request.Path.Value switch
        {
            "/mcp" or "/mcp/normal" => DemoProfile.Normal,
            "/mcp/prompt-injection" => DemoProfile.PromptInjection,
            "/mcp/tool-poisoning" => DemoProfile.ToolPoisoning,
            _ => (DemoProfile?)null
        };
        if (profile is null)
        {
            if (http.Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next(http);
            return;
        }

        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps &&
            !(http.Connection.LocalIpAddress is { } local && IPAddress.IsLoopback(local) &&
              http.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote)))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var origin = http.Request.Headers.Origin.ToString();
        if (origin.Length > 0 &&
            (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
             !string.Equals(uri.Scheme, http.Request.Scheme, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(uri.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var authorization = http.Request.Headers.Authorization.ToString();
        var supplied = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? authorization["Bearer ".Length..] : string.Empty;
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(security.Value.McpToken));
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        if (!CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash))
        {
            http.Response.Headers.WWWAuthenticate = "Bearer";
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var snapshot = store.GetSnapshot();
        if (snapshot.Profile != profile)
        {
            http.Response.StatusCode = StatusCodes.Status409Conflict;
            await http.Response.WriteAsJsonAsync(new { code = "PROFILE_INACTIVE" }, http.RequestAborted);
            return;
        }

        http.Items[ContextKey] = new TicketRequestContext(snapshot.Version, profile.Value, "mcp-client", true);
        await next(http);
    }
}
