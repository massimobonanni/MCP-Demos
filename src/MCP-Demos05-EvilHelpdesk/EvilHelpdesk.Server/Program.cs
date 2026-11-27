using EvilHelpdesk.Configuration;
using EvilHelpdesk.Endpoints;
using EvilHelpdesk.Mcp;
using EvilHelpdesk.Security;
using EvilHelpdesk.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using ModelContextProtocol.Protocol;
using System.Threading.RateLimiting;

await Program.CreateApp(args).RunAsync();

internal partial class Program
{
    internal static WebApplication CreateApp(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        // Protocol diagnostics can include client payloads; the audit records only allowlisted facts.
        builder.Logging.AddFilter("ModelContextProtocol", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.HttpLogging", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);

        var allowedHosts = builder.Configuration["AllowedHosts"]?.Split(
            ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        if (allowedHosts.Length == 0 || allowedHosts.Any(host => Uri.CheckHostName(host) is UriHostNameType.Unknown))
        {
            throw new InvalidOperationException("AllowedHosts must contain explicit host names or IP addresses.");
        }

        builder.Services.AddOptions<DemoOptions>()
            .Bind(builder.Configuration.GetSection(DemoOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services.AddOptions<DemoSecurityOptions>()
            .Bind(builder.Configuration.GetSection(DemoSecurityOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => !string.Equals(options.McpToken, options.OperatorCredential, StringComparison.Ordinal),
                "DemoSecurity:McpToken and DemoSecurity:OperatorCredential must be different.")
            .ValidateOnStart();

        builder.Services.AddHealthChecks();
        builder.Services.AddProblemDetails();
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.AllowDuplicateProperties = false);
        builder.Services.AddSingleton<OperatorSessions>();
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "EvilHelpdesk-Antiforgery";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "EvilHelpdesk-Operator";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = OperatorSessions.Duration;
                options.SlidingExpiration = false;
                options.Events.OnValidatePrincipal = context =>
                {
                    var sessions = context.HttpContext.RequestServices.GetRequiredService<OperatorSessions>();
                    if (!sessions.IsValid(context.Principal?.FindFirst(OperatorSessions.Claim)?.Value))
                    {
                        context.RejectPrincipal();
                    }
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(OperatorSecurity.Policy, policy =>
                policy.RequireAuthenticatedUser().RequireRole(OperatorSecurity.Policy));
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("operator-login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
                }));
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<TicketFixtureCatalog>();
        builder.Services.AddSingleton<DemoStateStore>();
        builder.Services.AddSingleton<TicketService>();
        builder.Services.AddSingleton<DemoControlService>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<TicketTools>();
        builder.Services.AddMcpServer(options =>
        {
            options.ServerInfo = new Implementation { Name = "evil-helpdesk", Version = "1.0.0" };
        })
            .WithHttpTransport()
            .WithListToolsHandler(TicketTools.ListAsync)
            .WithCallToolHandler(TicketTools.CallAsync);

        var app = builder.Build();
        _ = app.Services.GetRequiredService<DemoStateStore>();

        app.UseExceptionHandler();
        app.UseStatusCodePages(async context =>
        {
            var http = context.HttpContext;
            if (http.Request.Path.StartsWithSegments("/api/demo") || http.Request.Path.StartsWithSegments("/operator"))
            {
                await Results.Problem(statusCode: http.Response.StatusCode).ExecuteAsync(http);
            }
        });
        app.Use(OperatorSecurity.GuardAsync);
        app.UseMiddleware<McpRequestMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.Use(async (context, next) =>
        {
            context.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; " +
                "img-src 'none'; font-src 'none'; object-src 'none'; base-uri 'none'; " +
                "frame-ancestors 'none'; form-action 'self'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers.CacheControl = "no-store";
            await next(context);
        });
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapGet("/", () => Results.Redirect("/demo/"));
        app.MapHealthChecks("/health");
        app.MapGet("/operator/antiforgery", OperatorSecurity.Token);
        app.MapPost("/operator/login", OperatorSecurity.Login)
            .AddEndpointFilter(OperatorSecurity.ValidateCsrf)
            .RequireRateLimiting("operator-login");
        app.MapPost("/operator/logout", OperatorSecurity.Logout)
            .RequireAuthorization(OperatorSecurity.Policy)
            .AddEndpointFilter(OperatorSecurity.ValidateCsrf);
        app.MapDemoEndpoints();
        app.MapMcp("/mcp");
        app.MapMcp("/mcp/normal");
        app.MapMcp("/mcp/prompt-injection");
        app.MapMcp("/mcp/tool-poisoning");

        return app;
    }
}
