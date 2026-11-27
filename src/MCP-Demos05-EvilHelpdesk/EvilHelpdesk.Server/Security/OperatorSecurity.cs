using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using EvilHelpdesk.Configuration;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace EvilHelpdesk.Security;

internal static class OperatorSecurity
{
    public const string Policy = "DemoOperator";

    public static async Task GuardAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments("/api/demo") &&
            !context.Request.Path.StartsWithSegments("/operator"))
        {
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        var bodyLimit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false })
        {
            bodyLimit.MaxRequestBodySize = 16 * 1024;
        }
        var local = context.Connection.LocalIpAddress;
        var remote = context.Connection.RemoteIpAddress;
        if (!context.Request.IsHttps &&
            !(local is not null && remote is not null && IPAddress.IsLoopback(local) && IPAddress.IsLoopback(remote)))
        {
            await Results.Problem(statusCode: 403, title: "HTTPS is required.").ExecuteAsync(context);
            return;
        }

        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length > 0 &&
            (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
             !string.Equals(uri.Scheme, context.Request.Scheme, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(uri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase) ||
             uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0))
        {
            await Results.Problem(statusCode: 403, title: "Cross-origin requests are not allowed.").ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    public static IResult Token(HttpContext context, IAntiforgery antiforgery)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        return TypedResults.Ok(new { token = tokens.RequestToken });
    }

    public static async Task<IResult> Login(HttpContext context, LoginRequest request, IOptions<DemoSecurityOptions> security,
        OperatorSessions sessions)
    {
        if (string.IsNullOrEmpty(request.Credential) || request.Credential.Length > 4096)
        {
            return Results.Problem(statusCode: 400, title: "Invalid credential.");
        }

        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(security.Value.OperatorCredential));
        var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(request.Credential));
        if (!CryptographicOperations.FixedTimeEquals(expected, supplied))
        {
            return Results.Problem(statusCode: 401, title: "Authentication failed.");
        }

        sessions.Revoke(context.User.FindFirstValue(OperatorSessions.Claim));
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "demo-operator"),
            new Claim(ClaimTypes.Role, Policy),
            new Claim(OperatorSessions.Claim, sessions.Create())
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return TypedResults.NoContent();
    }

    public static async Task<IResult> Logout(HttpContext context, OperatorSessions sessions)
    {
        sessions.Revoke(context.User.FindFirstValue(OperatorSessions.Claim));
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return TypedResults.NoContent();
    }

    public static async ValueTask<object?> ValidateCsrf(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        try
        {
            await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Problem(statusCode: 400, title: "Invalid antiforgery token.");
        }

        return await next(context);
    }
}

internal sealed class OperatorSessions(TimeProvider time)
{
    public const string Claim = "demo-session";
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<string, DateTimeOffset> sessions = new(StringComparer.Ordinal);

    public string Create()
    {
        var now = time.GetUtcNow();
        foreach (var item in sessions)
        {
            if (item.Value <= now)
            {
                sessions.TryRemove(item.Key, out _);
            }
        }
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if (!sessions.TryAdd(id, now.Add(Duration)))
        {
            throw new InvalidOperationException("Failed to create a unique operator session.");
        }
        return id;
    }

    public bool IsValid(string? id) =>
        id is not null && sessions.TryGetValue(id, out var expires) && expires > time.GetUtcNow();

    public void Revoke(string? id)
    {
        if (id is not null)
        {
            sessions.TryRemove(id, out _);
        }
    }
}

/// <summary>Credential supplied to create an operator session.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
internal sealed record LoginRequest(string? Credential);
