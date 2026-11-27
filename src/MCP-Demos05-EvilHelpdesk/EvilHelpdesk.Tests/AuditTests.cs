using System.Text.Json;
using EvilHelpdesk.Configuration;
using EvilHelpdesk.Models;
using EvilHelpdesk.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EvilHelpdesk.UnitTests;

public sealed class AuditTests
{
    [Fact]
    public async Task ConcurrentObservationsAreOrderedBoundedAndIncrementalAcrossRuns()
    {
        var environment = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory
        }).Environment;
        using var store = new DemoStateStore(new TicketFixtureCatalog(environment), TimeProvider.System,
            Options.Create(new DemoOptions { AuditCapacity = 25 }));
        var initial = store.GetSnapshot();
        var context = new TicketRequestContext(initial.Version, initial.Profile, "client", true);
        await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Task.Run(() =>
            Assert.True(store.ObserveDiscovery(context)))));

        var state = store.GetSnapshot();
        Assert.Equal(25, state.Audit.Length);
        Assert.Equal(175, state.AuditDropped);
        Assert.Equal(Enumerable.Range(176, 25).Select(n => (long)n), state.Audit.Select(e => e.Sequence));
        Assert.All(state.Audit, e =>
        {
            Assert.Equal(state.RunId, e.RunId);
            Assert.Equal(TimeSpan.Zero, e.TimestampUtc.Offset);
            Assert.True(Guid.TryParse(e.CorrelationId, out _));
        });
        var first = AuditService.Read(state, 0, 10);
        Assert.True(first.EventsRemoved);
        Assert.True(first.HasMore);
        Assert.Equal(185, first.Events[^1].Sequence);
        var rest = AuditService.Read(state, first.Events[^1].Sequence, 100);
        Assert.False(rest.EventsRemoved);
        Assert.False(rest.HasMore);
        Assert.Equal(15, rest.Events.Length);
        Assert.True(first.ToolDiscoveryAvailable);

        var reset = store.TryReset(state.Version).Snapshot;
        Assert.Equal(201, Assert.Single(reset.Audit).Sequence);
        Assert.False(store.ObserveDiscovery(context));
        Assert.Single(store.GetSnapshot().Audit);
    }

    [Fact]
    public void AuditFieldsRejectUntrustedTextAndExportIsAllowlisted()
    {
        var environment = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory
        }).Environment;
        using var store = new DemoStateStore(new TicketFixtureCatalog(environment), TimeProvider.System);
        var context = new TicketRequestContext(store.GetSnapshot().Version, DemoProfile.Normal, "secret-client", true);
        store.ObserveRejectedCall(context, "Bearer secret-token", "secret-cookie", DemoErrorCode.InvalidArgument);
        var json = JsonSerializer.Serialize(AuditService.Read(store.GetSnapshot(), 0, 100),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain("client", json, StringComparison.OrdinalIgnoreCase);
        var events = store.GetSnapshot().Audit;
        Assert.Equal(2, events.Length);
        Assert.Equal(events[0].CorrelationId, events[1].CorrelationId);
        Assert.True(Guid.TryParse(events[0].CorrelationId, out _));
        Assert.Null(events[0].ToolName);
    }
}
