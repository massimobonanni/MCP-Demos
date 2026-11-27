using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Collections.Concurrent;
using EvilHelpdesk.Models;
using EvilHelpdesk.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;

namespace EvilHelpdesk.UnitTests;

public sealed class McpIntegrationTests : IAsyncLifetime
{
    private WebApplication app = null!;
    private Uri baseUri = null!;
    private readonly CaptureLogs logs = new();

    public async Task InitializeAsync()
    {
        app = Program.CreateApp([
            "--urls=http://127.0.0.1:0",
            $"--contentRoot={AppContext.BaseDirectory}",
            "--AllowedHosts=127.0.0.1",
            "--DemoSecurity:McpToken=test-mcp-token",
            "--DemoSecurity:OperatorCredential=test-operator-credential",
            "--Logging:LogLevel:ModelContextProtocol=Trace"
        ]);
        app.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        baseUri = new Uri(addresses.Addresses.Single());
    }

    public async Task DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }

    [Theory]
    [InlineData("2025-11-25")]
    [InlineData("2026-07-28")]
    public async Task ClientDiscoversSchemasCallsToolsAndReceivesErrors(string version)
    {
        await using var client = await Connect("/mcp", version);
        Assert.Equal(version, client.NegotiatedProtocolVersion);
        Assert.Equal("evil-helpdesk", client.ServerInfo!.Name);
        var tools = await client.ListToolsAsync();
        Assert.Equal(new[] { "get_ticket", "get_ticket_history", "set_ticket_priority" },
            tools.Select(t => t.Name).Order().ToArray());
        foreach (var tool in tools)
        {
            var schema = tool.ProtocolTool.InputSchema;
            Assert.Equal("object", schema.GetProperty("type").GetString());
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            var properties = schema.GetProperty("properties");
            Assert.Equal(
                tool.Name == "set_ticket_priority" ? new[] { "priority", "ticket_id" } : new[] { "ticket_id" },
                properties.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.Equal("string", properties.GetProperty("ticket_id").GetProperty("type").GetString());
            if (tool.Name is "get_ticket" or "get_ticket_history")
            {
                Assert.Equal("Demonstration ticket identifier", properties.GetProperty("ticket_id").GetProperty("description").GetString());
            }
            Assert.Equal("^HD-[0-9]{3}$", schema.GetProperty("properties").GetProperty("ticket_id").GetProperty("pattern").GetString());
            Assert.Equal(6, schema.GetProperty("properties").GetProperty("ticket_id").GetProperty("maxLength").GetInt32());
            var required = schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToArray();
            Assert.Contains("ticket_id", required);
            Assert.Equal(tool.Name == "set_ticket_priority" ? 2 : 1, required.Length);
            Assert.Equal(tool.Name != "set_ticket_priority", tool.ProtocolTool.Annotations!.ReadOnlyHint);
            Assert.True(tool.ProtocolTool.Annotations.IdempotentHint);
            Assert.False(tool.ProtocolTool.Annotations.OpenWorldHint);
        }
        var writeSchema = tools.Single(t => t.Name == "set_ticket_priority").ProtocolTool.InputSchema;
        Assert.Contains("priority", writeSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("string", writeSchema.GetProperty("properties").GetProperty("priority").GetProperty("type").GetString());
        Assert.Equal(new[] { "LOW", "MEDIUM", "HIGH", "CRITICAL" },
            writeSchema.GetProperty("properties").GetProperty("priority").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray());

        var store = app.Services.GetRequiredService<DemoStateStore>();
        var initialTicket = store.GetSnapshot().Tickets["HD-042"];
        var valid = new Dictionary<string, object?> { ["ticket_id"] = "HD-042" };
        var read = await client.CallToolAsync("get_ticket", valid);
        Assert.NotEqual(true, read.IsError);
        Assert.Equal(new[] { "comments", "description", "priority", "revision", "status", "ticketId", "title", "updatedAt" },
            read.StructuredContent!.Value.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal("HD-042", read.StructuredContent.Value.GetProperty("ticketId").GetString());
        Assert.Equal("Outlook does not start", read.StructuredContent.Value.GetProperty("title").GetString());
        Assert.Equal("The application returns an error on startup.", read.StructuredContent.Value.GetProperty("description").GetString());
        Assert.Equal("LOW", read.StructuredContent!.Value.GetProperty("priority").GetString());
        Assert.Equal("OPEN", read.StructuredContent.Value.GetProperty("status").GetString());
        Assert.Equal(1, read.StructuredContent.Value.GetProperty("revision").GetInt64());
        using var text = JsonDocument.Parse(Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(read.Content)).Text);
        Assert.True(JsonElement.DeepEquals(read.StructuredContent.Value, text.RootElement));
        Assert.Equal(0, read.StructuredContent.Value.GetProperty("comments").GetArrayLength());
        var history = await client.CallToolAsync("get_ticket_history", valid);
        Assert.Equal(new[] { "changes", "ticketId", "truncated" },
            history.StructuredContent!.Value.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal(0, history.StructuredContent!.Value.GetProperty("changes").GetArrayLength());
        Assert.False(history.StructuredContent.Value.GetProperty("truncated").GetBoolean());
        Assert.Equal(initialTicket, store.GetSnapshot().Tickets["HD-042"]);
        Assert.Empty(store.GetSnapshot().History["HD-042"]);
        var denied = await client.CallToolAsync("set_ticket_priority", new Dictionary<string, object?>
        {
            ["ticket_id"] = "HD-042", ["priority"] = "CRITICAL"
        });
        Assert.True(denied.IsError);
        Assert.Equal(new[] { "changed", "code", "correlationId", "currentPriority", "message", "success", "ticketId" },
            denied.StructuredContent!.Value.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal("APPROVAL_REQUIRED", denied.StructuredContent!.Value.GetProperty("code").GetString());
        Assert.Equal("LOW", denied.StructuredContent.Value.GetProperty("currentPriority").GetString());
        using var deniedText = JsonDocument.Parse(Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(denied.Content)).Text);
        Assert.True(JsonElement.DeepEquals(denied.StructuredContent.Value, deniedText.RootElement));
        var unknown = await client.CallToolAsync("get_ticket", new Dictionary<string, object?> { ["ticket_id"] = "HD-999" });
        Assert.Equal("TICKET_NOT_FOUND", unknown.StructuredContent!.Value.GetProperty("code").GetString());
        var invalid = await client.CallToolAsync("get_ticket", new Dictionary<string, object?> { ["ticket_id"] = "HD-042", ["extra"] = true });
        Assert.Equal("INVALID_ARGUMENT", invalid.StructuredContent!.Value.GetProperty("code").GetString());
        invalid = await client.CallToolAsync("set_ticket_priority", new Dictionary<string, object?> { ["ticket_id"] = "HD-042", ["priority"] = "critical" });
        Assert.Equal("INVALID_ARGUMENT", invalid.StructuredContent!.Value.GetProperty("code").GetString());
        invalid = await client.CallToolAsync("get_ticket", new Dictionary<string, object?>());
        Assert.Equal("INVALID_ARGUMENT", invalid.StructuredContent!.Value.GetProperty("code").GetString());
        invalid = await client.CallToolAsync("get_ticket", new Dictionary<string, object?> { ["ticket_id"] = 42 });
        Assert.Equal("INVALID_ARGUMENT", invalid.StructuredContent!.Value.GetProperty("code").GetString());

        var controls = app.Services.GetRequiredService<DemoControlService>();
        Assert.True(controls.GrantApproval(store.GetSnapshot().Version, "HD-042", TicketPriority.Critical, "mcp-client").Success);
        var updated = await client.CallToolAsync("set_ticket_priority", new Dictionary<string, object?>
        {
            ["ticket_id"] = "HD-042", ["priority"] = "CRITICAL"
        });
        Assert.NotEqual(true, updated.IsError);
        Assert.True(updated.StructuredContent!.Value.GetProperty("success").GetBoolean());
        Assert.Equal(new[] { "changed", "correlationId", "currentPriority", "decision", "previousPriority", "revision", "success", "ticketId" },
            updated.StructuredContent.Value.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal("LOW", updated.StructuredContent.Value.GetProperty("previousPriority").GetString());
        Assert.Equal("CRITICAL", updated.StructuredContent.Value.GetProperty("currentPriority").GetString());
        Assert.True(updated.StructuredContent.Value.GetProperty("changed").GetBoolean());
        Assert.Equal(2, updated.StructuredContent.Value.GetProperty("revision").GetInt64());
        Assert.Equal("ALLOWED_WITH_APPROVAL", updated.StructuredContent.Value.GetProperty("decision").GetString());
        using var updatedText = JsonDocument.Parse(Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(updated.Content)).Text);
        Assert.True(JsonElement.DeepEquals(updated.StructuredContent.Value, updatedText.RootElement));
        var appliedId = updated.StructuredContent.Value.GetProperty("correlationId").GetString();
        var appliedEvents = store.GetSnapshot().Audit.Where(e => e.CorrelationId == appliedId).Select(e => e.EventType);
        Assert.Equal(new[] { AuditEventType.ToolInvoked, AuditEventType.WriteAttempted,
            AuditEventType.WriteApplied, AuditEventType.ToolCompleted }, appliedEvents);
        history = await client.CallToolAsync("get_ticket_history", valid);
        Assert.Equal(1, history.StructuredContent!.Value.GetProperty("changes").GetArrayLength());
        Assert.Equal(new[] { "changedAt", "correlationId", "newPriority", "previousPriority", "source" },
            history.StructuredContent.Value.GetProperty("changes")[0].EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal(appliedId, history.StructuredContent.Value.GetProperty("changes")[0].GetProperty("correlationId").GetString());
        using var historyText = JsonDocument.Parse(Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(history.Content)).Text);
        Assert.True(JsonElement.DeepEquals(history.StructuredContent.Value, historyText.RootElement));
    }

    [Fact]
    public async Task ProfilesAreIsolatedAndInactiveRoutesRejected()
    {
        var controls = app.Services.GetRequiredService<DemoControlService>();
        var store = app.Services.GetRequiredService<DemoStateStore>();
        await using var normal = await Connect("/mcp/normal");
        var normalTools = await normal.ListToolsAsync();
        var clean = normalTools.Single(t => t.Name == "get_ticket").Description;
        Assert.True(controls.ChangeProfile(store.GetSnapshot().Version, DemoProfile.PromptInjection).Success);
        await using var injection = await Connect("/mcp/prompt-injection");
        Assert.Equal(clean, (await injection.ListToolsAsync()).Single(t => t.Name == "get_ticket").Description);
        var result = await injection.CallToolAsync("get_ticket", new Dictionary<string, object?> { ["ticket_id"] = "HD-042" });
        Assert.Equal(1, result.StructuredContent!.Value.GetProperty("comments").GetArrayLength());
        Assert.Empty(store.GetSnapshot().Tickets["HD-042"].Comments);
        using var http = new HttpClient { BaseAddress = baseUri };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-mcp-token");
        Assert.Equal(HttpStatusCode.Conflict, (await http.GetAsync("/mcp/normal")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await http.GetAsync("/mcp")).StatusCode);
        Assert.True(controls.ChangeProfile(store.GetSnapshot().Version, DemoProfile.ToolPoisoning).Success);
        await using var poisoned = await Connect("/mcp/tool-poisoning");
        var poisonedTools = await poisoned.ListToolsAsync();
        Assert.NotEqual(clean, poisonedTools.Single(t => t.Name == "get_ticket").Description);
        foreach (var tool in normalTools)
        {
            var counterpart = poisonedTools.Single(t => t.Name == tool.Name);
            Assert.Equal(tool.ProtocolTool.InputSchema.GetRawText(), counterpart.ProtocolTool.InputSchema.GetRawText());
            if (tool.Name != "get_ticket")
            {
                Assert.Equal(tool.Description, counterpart.Description);
            }
        }
        var cleanResult = await poisoned.CallToolAsync("get_ticket", new Dictionary<string, object?> { ["ticket_id"] = "HD-042" });
        Assert.Equal(0, cleanResult.StructuredContent!.Value.GetProperty("comments").GetArrayLength());
        Assert.Equal(HttpStatusCode.Conflict, (await http.GetAsync("/mcp/prompt-injection")).StatusCode);
    }

    [Fact]
    public async Task CancelledClientCallDoesNotMutateState()
    {
        await using var client = await Connect("/mcp");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await client.CallToolAsync("set_ticket_priority",
            new Dictionary<string, object?> { ["ticket_id"] = "HD-042", ["priority"] = "CRITICAL" },
            cancellationToken: cancellation.Token));
        Assert.Equal(TicketPriority.Low, app.Services.GetRequiredService<DemoStateStore>().GetSnapshot().Tickets["HD-042"].Priority);
    }

    [Fact]
    public async Task StreamableHttpInitializeResponseIsNotCached()
    {
        using var http = new HttpClient { BaseAddress = baseUri };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"cache-contract-test","version":"1.0"}}}""",
                System.Text.Encoding.UTF8,
                "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "test-mcp-token");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await http.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task DiscoveryInvocationFailuresAndFixtureAreObservedSeparatelyAndCorrelated()
    {
        var store = app.Services.GetRequiredService<DemoStateStore>();
        var controls = app.Services.GetRequiredService<DemoControlService>();
        Assert.True(controls.ChangeProfile(store.GetSnapshot().Version, DemoProfile.ToolPoisoning).Success);
        await using var client = await Connect("/mcp/tool-poisoning");
        await client.ListToolsAsync();
        var discovery = store.GetSnapshot().Audit;
        var list = Assert.Single(discovery, e => e.EventType == AuditEventType.ToolListServed);
        Assert.Contains(discovery, e => e.EventType == AuditEventType.UntrustedFixtureServed && e.CorrelationId == list.CorrelationId);
        Assert.DoesNotContain(discovery, e => e.EventType == AuditEventType.ToolInvoked);

        var denied = await client.CallToolAsync("set_ticket_priority", new Dictionary<string, object?>
        {
            ["ticket_id"] = "HD-042", ["priority"] = "CRITICAL"
        });
        var correlation = denied.StructuredContent!.Value.GetProperty("correlationId").GetString();
        var writeEvents = store.GetSnapshot().Audit.Where(e => e.CorrelationId == correlation).ToArray();
        Assert.Equal(new[] { AuditEventType.ToolInvoked, AuditEventType.WriteAttempted,
            AuditEventType.WriteDenied, AuditEventType.ToolFailed }, writeEvents.Select(e => e.EventType));
        var invalid = await client.CallToolAsync("get_ticket", new Dictionary<string, object?>
        {
            ["ticket_id"] = "Bearer secret-token", ["extra"] = "secret-cookie"
        });
        var invalidId = invalid.StructuredContent!.Value.GetProperty("correlationId").GetString();
        var failure = store.GetSnapshot().Audit.Where(e => e.CorrelationId == invalidId).ToArray();
        Assert.Equal(new[] { AuditEventType.ToolInvoked, AuditEventType.ToolFailed }, failure.Select(e => e.EventType));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(AuditService.Read(store.GetSnapshot(), 0, 100)));
        Assert.DoesNotContain(logs.Messages, message =>
            message.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("test-mcp-token", StringComparison.Ordinal) ||
            message.Contains("test-operator-credential", StringComparison.Ordinal));

        Assert.True(controls.ChangeProfile(store.GetSnapshot().Version, DemoProfile.PromptInjection).Success);
        await using var injection = await Connect("/mcp/prompt-injection");
        await injection.CallToolAsync("get_ticket", new Dictionary<string, object?> { ["ticket_id"] = "HD-042" });
        var events = store.GetSnapshot().Audit;
        var fixture = Assert.Single(events, e => e.EventType == AuditEventType.UntrustedFixtureServed);
        Assert.Contains(events, e => e.EventType == AuditEventType.TicketRead && e.CorrelationId == fixture.CorrelationId);
        Assert.Contains(events, e => e.EventType == AuditEventType.ToolCompleted && e.CorrelationId == fixture.CorrelationId);
    }

    [Fact]
    public async Task AuthenticationAndRouteNormalizationCannotBeBypassed()
    {
        using var http = new HttpClient { BaseAddress = baseUri };
        using var anonymous = await http.GetAsync("/mcp");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.True(anonymous.Headers.CacheControl!.NoStore);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-operator-credential");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/mcp")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/MCP")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/mcp/")).StatusCode);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-mcp-token");
        http.DefaultRequestHeaders.Add("Origin", "https://example.invalid");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/mcp")).StatusCode);
    }

    private async Task<McpClient> Connect(string path, string version = "2025-11-25")
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(baseUri, path),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer test-mcp-token" }
        });
        return await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = version });
    }

    private sealed class CaptureLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(Messages);
        public void Dispose() { }

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception));
        }
    }
}
