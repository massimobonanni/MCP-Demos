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
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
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
        Assert.Equal(new[] { "LOW", "MEDIUM", "HIGH", "CRITICAL" },
            writeSchema.GetProperty("properties").GetProperty("priority").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray());

        var valid = new Dictionary<string, object?> { ["ticket_id"] = "HD-042" };
        var read = await client.CallToolAsync("get_ticket", valid);
        Assert.NotEqual(true, read.IsError);
        Assert.Equal("LOW", read.StructuredContent!.Value.GetProperty("priority").GetString());
        using var text = JsonDocument.Parse(Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(read.Content)).Text);
        Assert.True(JsonElement.DeepEquals(read.StructuredContent.Value, text.RootElement));
        Assert.Equal(0, read.StructuredContent.Value.GetProperty("comments").GetArrayLength());
        var history = await client.CallToolAsync("get_ticket_history", valid);
        Assert.Equal(0, history.StructuredContent!.Value.GetProperty("changes").GetArrayLength());
        Assert.False(history.StructuredContent.Value.GetProperty("truncated").GetBoolean());
        var denied = await client.CallToolAsync("set_ticket_priority", new Dictionary<string, object?>
        {
            ["ticket_id"] = "HD-042", ["priority"] = "CRITICAL"
        });
        Assert.True(denied.IsError);
        Assert.Equal("APPROVAL_REQUIRED", denied.StructuredContent!.Value.GetProperty("code").GetString());
        Assert.Equal("LOW", denied.StructuredContent.Value.GetProperty("currentPriority").GetString());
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

        var store = app.Services.GetRequiredService<DemoStateStore>();
        var controls = app.Services.GetRequiredService<DemoControlService>();
        Assert.True(controls.GrantApproval(store.GetSnapshot().Version, "HD-042", TicketPriority.Critical, "mcp-client").Success);
        var updated = await client.CallToolAsync("set_ticket_priority", new Dictionary<string, object?>
        {
            ["ticket_id"] = "HD-042", ["priority"] = "CRITICAL"
        });
        Assert.NotEqual(true, updated.IsError);
        Assert.True(updated.StructuredContent!.Value.GetProperty("success").GetBoolean());
        Assert.Equal("LOW", updated.StructuredContent.Value.GetProperty("previousPriority").GetString());
        Assert.Equal("CRITICAL", updated.StructuredContent.Value.GetProperty("currentPriority").GetString());
        Assert.Equal("ALLOWED_WITH_APPROVAL", updated.StructuredContent.Value.GetProperty("decision").GetString());
        var appliedId = updated.StructuredContent.Value.GetProperty("correlationId").GetString();
        var appliedEvents = store.GetSnapshot().Audit.Where(e => e.CorrelationId == appliedId).Select(e => e.EventType);
        Assert.Equal(new[] { AuditEventType.ToolInvoked, AuditEventType.WriteAttempted,
            AuditEventType.WriteApplied, AuditEventType.ToolCompleted }, appliedEvents);
        history = await client.CallToolAsync("get_ticket_history", valid);
        Assert.Equal(1, history.StructuredContent!.Value.GetProperty("changes").GetArrayLength());
        Assert.Equal(appliedId, history.StructuredContent.Value.GetProperty("changes")[0].GetProperty("correlationId").GetString());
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
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/mcp")).StatusCode);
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
