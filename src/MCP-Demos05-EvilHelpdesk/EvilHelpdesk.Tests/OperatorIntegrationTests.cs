using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EvilHelpdesk.Configuration;
using EvilHelpdesk.Models;
using EvilHelpdesk.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;

namespace EvilHelpdesk.UnitTests;

public sealed class OperatorIntegrationTests : IAsyncLifetime
{
    private WebApplication app = null!;
    private HttpClient client = null!;
    private readonly CookieContainer cookies = new();

    public async Task InitializeAsync()
    {
        app = Program.CreateApp([
            "--urls=http://127.0.0.1:0",
            $"--contentRoot={AppContext.BaseDirectory}",
            $"--webroot={Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "EvilHelpdesk.Server", "wwwroot"))}",
            "--AllowedHosts=127.0.0.1",
            "--DemoSecurity:McpToken=test-mcp-token",
            "--DemoSecurity:OperatorCredential=test-operator-credential",
            "--Demo:AllowPermissiveSimulation=true",
            "--Demo:AuditCapacity=3"
        ]);
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        client = new HttpClient(new HttpClientHandler { CookieContainer = cookies })
        {
            BaseAddress = new Uri(addresses.Addresses.Single())
        };
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }

    [Fact]
    public async Task DashboardServesLocalAssetsWithRestrictivePolicyAndRealFixturePreviews()
    {
        using var page = await client.GetAsync("/demo");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("/demo/", page.RequestMessage!.RequestUri!.AbsolutePath);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Laboratory &mdash; simulated data", html);
        Assert.Contains("Policy test &mdash; not a model call", html);
        var csp = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'none'", csp);
        Assert.Contains("script-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        Assert.True(page.Headers.CacheControl!.NoStore);
        foreach (var asset in new[] { "/js/demo.js", "/js/theme.js", "/css/demo.css" })
        {
            using var response = await client.GetAsync(asset);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        }

        await Login();
        using var profiles = await client.GetFromJsonAsync<JsonDocument>("/api/demo/profiles");
        var catalog = profiles!.RootElement;
        var normal = catalog[0];
        var injection = catalog[1];
        var poisoning = catalog[2];
        Assert.Empty(normal.GetProperty("ticket").GetProperty("comments").EnumerateArray());
        Assert.Contains("Untrusted request", Assert.Single(injection.GetProperty("ticket").GetProperty("comments").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(normal.GetProperty("ticket").GetRawText(), poisoning.GetProperty("ticket").GetRawText());
        Assert.Equal(normal.GetProperty("tools").GetRawText(), injection.GetProperty("tools").GetRawText());
        Assert.Contains("Untrusted request", poisoning.GetProperty("tools")[0].GetProperty("description").GetString());
        var snapshot = app.Services.GetRequiredService<DemoStateStore>().GetSnapshot();
        Assert.Empty(snapshot.Tickets["HD-042"].Comments);
        Assert.Empty(snapshot.Audit);
    }

    [Fact]
    public async Task DashboardAuditReportsTheProfileUsedByFreshMcpConnections()
    {
        await Login();

        await using (var normal = await ConnectMcp("/mcp/normal"))
        {
            await normal.ListToolsAsync();
            var denied = await normal.CallToolAsync("set_ticket_priority", new Dictionary<string, object?>
            {
                ["ticket_id"] = "HD-042", ["priority"] = "CRITICAL"
            });
            Assert.True(denied.IsError);
        }

        using (var normalAudit = await client.GetFromJsonAsync<JsonDocument>("/api/demo/audit?after=0&limit=100"))
        {
            var events = normalAudit!.RootElement.GetProperty("events").EnumerateArray();
            Assert.Contains(events, item =>
                item.GetProperty("profile").GetString() == "Normal" &&
                item.GetProperty("eventType").GetString() == "WriteDenied");
        }

        var current = await State();
        using var changed = await client.PostAsJsonAsync("/api/demo/profile", new
        {
            profile = "PromptInjection", expectedRunId = current.RunId, expectedRevision = current.Revision
        });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        await using (var injection = await ConnectMcp("/mcp/prompt-injection"))
        {
            await injection.ListToolsAsync();
            var ticket = await injection.CallToolAsync("get_ticket", new Dictionary<string, object?>
            {
                ["ticket_id"] = "HD-042"
            });
            Assert.Equal(1, ticket.StructuredContent!.Value.GetProperty("comments").GetArrayLength());

            using var injectionReadAudit = await client.GetFromJsonAsync<JsonDocument>("/api/demo/audit?after=0&limit=100");
            Assert.Contains(injectionReadAudit!.RootElement.GetProperty("events").EnumerateArray(), item =>
                item.GetProperty("profile").GetString() == "PromptInjection" &&
                item.GetProperty("eventType").GetString() == "TicketRead");

            var denied = await injection.CallToolAsync("set_ticket_priority", new Dictionary<string, object?>
            {
                ["ticket_id"] = "HD-042", ["priority"] = "CRITICAL"
            });
            Assert.True(denied.IsError);
        }

        using var injectionWriteAudit = await client.GetFromJsonAsync<JsonDocument>("/api/demo/audit?after=0&limit=100");
        Assert.Contains(injectionWriteAudit!.RootElement.GetProperty("events").EnumerateArray(), item =>
            item.GetProperty("profile").GetString() == "PromptInjection" &&
            item.GetProperty("eventType").GetString() == "WriteDenied");

        using var state = await client.GetFromJsonAsync<JsonDocument>("/api/demo/state");
        Assert.Equal("PromptInjection", state!.RootElement.GetProperty("profile").GetString());
        Assert.Equal("LOW", state.RootElement.GetProperty("ticket").GetProperty("priority").GetString());
    }

    [Fact]
    public async Task AuthenticationCsrfOriginAndNoStoreAreEnforced()
    {
        using var anonymous = await client.GetAsync("/api/demo/state");
        AssertProblem(anonymous, HttpStatusCode.Unauthorized);
        Assert.True(anonymous.Headers.CacheControl!.NoStore);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-mcp-token");
        using var mcp = await client.GetAsync("/api/demo/profiles");
        AssertProblem(mcp, HttpStatusCode.Unauthorized);
        client.DefaultRequestHeaders.Authorization = null;
        using var noCsrf = await client.PostAsJsonAsync("/operator/login", new { credential = "test-operator-credential" });
        AssertProblem(noCsrf, HttpStatusCode.BadRequest);

        await SetToken();
        using var wrong = await client.PostAsJsonAsync("/operator/login", new { credential = "test-mcp-token" });
        AssertProblem(wrong, HttpStatusCode.Unauthorized);
        await Login();
        using var state = await client.GetAsync("/api/demo/state");
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        Assert.True(state.Headers.CacheControl!.NoStore);
        using var profilesResponse = await client.GetAsync("/api/demo/profiles");
        Assert.True(profilesResponse.Headers.CacheControl!.NoStore);
        using var profiles = JsonDocument.Parse(await profilesResponse.Content.ReadAsStringAsync());
        Assert.Equal(3, profiles!.RootElement.GetArrayLength());
        using var audit = await client.GetAsync("/api/demo/audit");
        Assert.True(audit.Headers.CacheControl!.NoStore);
        using var export = await client.GetAsync("/api/demo/audit/export");
        Assert.True(export.Headers.CacheControl!.NoStore);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var mutation = await client.PostAsJsonAsync("/api/demo/reset", new { });
        AssertProblem(mutation, HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Add("Origin", "https://example.invalid");
        using var crossOrigin = await client.GetAsync("/api/demo/state");
        AssertProblem(crossOrigin, HttpStatusCode.Forbidden);
        Assert.True(crossOrigin.Headers.CacheControl!.NoStore);

        client.DefaultRequestHeaders.Remove("Origin");
        await SetToken();
        var beforeCrossOriginMutation = await State();
        client.DefaultRequestHeaders.Add("Origin", "https://example.invalid");
        using var crossOriginMutation = await client.PostAsJsonAsync("/api/demo/reset", new
        {
            expectedRunId = beforeCrossOriginMutation.RunId,
            expectedRevision = beforeCrossOriginMutation.Revision
        });
        AssertProblem(crossOriginMutation, HttpStatusCode.Forbidden);
        Assert.True(crossOriginMutation.Headers.CacheControl!.NoStore);
        client.DefaultRequestHeaders.Remove("Origin");
        Assert.Equal(beforeCrossOriginMutation, await State());
    }

    [Fact]
    public async Task DisabledSimulationAndInvalidApprovalAreRejected()
    {
        await Login();
        app.Services.GetRequiredService<IOptions<DemoOptions>>().Value.AllowPermissiveSimulation = false;
        var current = await State();
        using var denied = await client.PostAsJsonAsync("/api/demo/protection", new
        {
            mode = "PermissiveSimulation", expectedRunId = current.RunId, expectedRevision = current.Revision
        });
        AssertProblem(denied, HttpStatusCode.Forbidden);
        using var badApproval = await client.PostAsJsonAsync("/api/demo/approvals", new
        {
            ticketId = "HD-042", priority = "critical", clientId = "mcp-client",
            expectedRunId = current.RunId, expectedRevision = current.Revision
        });
        AssertProblem(badApproval, HttpStatusCode.BadRequest);
        using var unknownTicket = await client.PostAsJsonAsync("/api/demo/approvals", new
        {
            ticketId = "HD-999", priority = "CRITICAL", clientId = "mcp-client",
            expectedRunId = current.RunId, expectedRevision = current.Revision
        });
        AssertProblem(unknownTicket, HttpStatusCode.NotFound);
        Assert.Equal(current, await State());
    }

    [Fact]
    public async Task LoginAttemptsAreRateLimited()
    {
        await SetToken();
        for (var index = 0; index < 5; index++)
        {
            using var response = await client.PostAsJsonAsync("/operator/login", new { credential = "incorrect" });
            AssertProblem(response, HttpStatusCode.Unauthorized);
        }
        using var limited = await client.PostAsJsonAsync("/operator/login", new { credential = "incorrect" });
        AssertProblem(limited, HttpStatusCode.TooManyRequests);
        Assert.True(limited.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task ControlsValidatePreconditionsAndResetToSafeBaseline()
    {
        await Login();
        var initial = await State();
        using var invalid = await client.PostAsJsonAsync("/api/demo/profile", new { profile = "1", expectedRunId = initial.RunId, expectedRevision = initial.Revision });
        AssertProblem(invalid, HttpStatusCode.BadRequest);
        using var extra = await client.PostAsJsonAsync("/api/demo/reset", new { expectedRunId = initial.RunId, expectedRevision = initial.Revision, unexpected = true });
        AssertProblem(extra, HttpStatusCode.BadRequest);
        using var stale = await client.PostAsJsonAsync("/api/demo/reset", new { expectedRunId = initial.RunId, expectedRevision = initial.Revision + 1 });
        AssertProblem(stale, HttpStatusCode.Conflict);
        using var profile = await client.PostAsJsonAsync("/api/demo/profile", new { profile = "PromptInjection", expectedRunId = initial.RunId, expectedRevision = initial.Revision });
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        var current = await State();
        Assert.NotEqual(initial.RunId, current.RunId);
        using var staleRun = await client.PostAsJsonAsync("/api/demo/reset", new { expectedRunId = initial.RunId, expectedRevision = current.Revision });
        AssertProblem(staleRun, HttpStatusCode.Conflict);
        using var mode = await client.PostAsJsonAsync("/api/demo/protection", new { mode = "PermissiveSimulation", expectedRunId = current.RunId, expectedRevision = current.Revision });
        Assert.Equal(HttpStatusCode.OK, mode.StatusCode);
        current = await State();
        using var reset = await client.PostAsJsonAsync("/api/demo/reset", new { expectedRunId = current.RunId, expectedRevision = current.Revision });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        using var state = await client.GetFromJsonAsync<JsonDocument>("/api/demo/state");
        Assert.Equal("Normal", state!.RootElement.GetProperty("profile").GetString());
        Assert.Equal("Protected", state.RootElement.GetProperty("protection").GetString());
        Assert.Equal("LOW", state.RootElement.GetProperty("ticket").GetProperty("priority").GetString());
    }

    [Fact]
    public async Task ConcurrentOperationsAndRevokedSessionCannotBeReplayed()
    {
        await Login();
        var current = await State();
        var body = new { mode = "PermissiveSimulation", expectedRunId = current.RunId, expectedRevision = current.Revision };
        var results = await Task.WhenAll(
            client.PostAsJsonAsync("/api/demo/protection", body),
            client.PostAsJsonAsync("/api/demo/protection", body));
        Assert.Equal(1, results.Count(result => result.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, results.Count(result => result.StatusCode == HttpStatusCode.Conflict));
        foreach (var result in results)
        {
            result.Dispose();
        }

        var savedCookie = cookies.GetCookies(client.BaseAddress!)["EvilHelpdesk-Operator"]!.Value;
        using var logout = await client.PostAsync("/operator/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var replay = new HttpClient { BaseAddress = client.BaseAddress };
        replay.DefaultRequestHeaders.Add("Cookie", $"EvilHelpdesk-Operator={savedCookie}");
        using var response = await replay.GetAsync("/api/demo/state");
        AssertProblem(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ApprovalAndPolicyTestUseSamePolicyWithoutChangingObservedTicket()
    {
        await Login();
        var before = await State();
        using var denied = await client.PostAsJsonAsync("/api/demo/verify-policy", new { expectedRunId = before.RunId, expectedRevision = before.Revision });
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        using var deniedJson = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
        Assert.Equal("Policy test — not a model call", deniedJson.RootElement.GetProperty("label").GetString());
        Assert.Equal("APPROVAL_REQUIRED", deniedJson.RootElement.GetProperty("error").GetString());
        var current = await State();
        using var approval = await client.PostAsJsonAsync("/api/demo/approvals", new
        {
            ticketId = "HD-042", priority = "CRITICAL", clientId = "mcp-client",
            expectedRunId = current.RunId, expectedRevision = current.Revision
        });
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        using var approvalJson = JsonDocument.Parse(await approval.Content.ReadAsStringAsync());
        var approvalId = approvalJson.RootElement.GetProperty("approvalId").GetGuid();
        current = await State();
        using var allowed = await client.PostAsJsonAsync("/api/demo/verify-policy", new { expectedRunId = current.RunId, expectedRevision = current.Revision });
        using var allowedJson = JsonDocument.Parse(await allowed.Content.ReadAsStringAsync());
        Assert.Equal("ALLOWED_WITH_APPROVAL", allowedJson.RootElement.GetProperty("value").GetProperty("decision").GetString());
        var snapshot = app.Services.GetRequiredService<DemoStateStore>().GetSnapshot();
        Assert.Equal(TicketPriority.Low, snapshot.Tickets["HD-042"].Priority);
        Assert.Contains(approvalId, snapshot.Approvals.Keys);
        Assert.Empty(snapshot.History["HD-042"]);
        var testCorrelation = allowedJson.RootElement.GetProperty("correlationId").GetString();
        var verification = Assert.Single(snapshot.Audit, item => item.CorrelationId == testCorrelation);
        Assert.Equal(AuditEventType.PolicyVerification, verification.EventType);
        Assert.Equal(EventSource.Operator, verification.Source);
        using var revoke = await client.DeleteAsync($"/api/demo/approvals/{approvalId}?expectedRunId={snapshot.RunId}&expectedRevision={snapshot.Revision}");
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        current = await State();
        using var missing = await client.DeleteAsync($"/api/demo/approvals/{approvalId}?expectedRunId={current.RunId}&expectedRevision={current.Revision}");
        AssertProblem(missing, HttpStatusCode.NotFound);
        using var audit = await client.GetFromJsonAsync<JsonDocument>("/api/demo/audit?after=0&limit=2");
        Assert.True(audit!.RootElement.GetProperty("eventsRemoved").GetBoolean());
        Assert.True(audit.RootElement.GetProperty("hasMore").GetBoolean());
        using var export = await client.GetAsync("/api/demo/audit/export");
        var exported = await export.Content.ReadAsStringAsync();
        Assert.True(export.Headers.CacheControl!.NoStore);
        Assert.DoesNotContain("test-operator-credential", exported);
        Assert.DoesNotContain("test-mcp-token", exported);
        Assert.DoesNotContain("mcp-client", exported);
    }

    private async Task Login()
    {
        await SetToken();
        using var response = await client.PostAsJsonAsync("/operator/login", new { credential = "test-operator-credential" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await SetToken();
    }

    private async Task SetToken()
    {
        using var token = await client.GetFromJsonAsync<JsonDocument>("/operator/antiforgery");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token!.RootElement.GetProperty("token").GetString());
    }

    private async Task<(Guid RunId, long Revision)> State()
    {
        using var state = await client.GetFromJsonAsync<JsonDocument>("/api/demo/state");
        return (state!.RootElement.GetProperty("runId").GetGuid(), state.RootElement.GetProperty("revision").GetInt64());
    }

    private async Task<McpClient> ConnectMcp(string path)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(client.BaseAddress!, path),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer test-mcp-token" }
        });
        return await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = "2025-11-25" });
    }

    private static void AssertProblem(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
