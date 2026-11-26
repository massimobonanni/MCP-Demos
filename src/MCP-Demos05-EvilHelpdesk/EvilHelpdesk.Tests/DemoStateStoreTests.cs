using System.Text.Json;
using EvilHelpdesk.Models;
using EvilHelpdesk.Services;
using Microsoft.Extensions.Hosting;

namespace EvilHelpdesk.UnitTests;

public sealed class DemoStateStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BaselineUsesTheExactCleanSyntheticFixture()
    {
        var store = CreateStore();
        var state = store.GetSnapshot();
        var ticket = Assert.Single(state.Tickets).Value;

        Assert.NotEqual(Guid.Empty, state.RunId);
        Assert.Equal(1, state.Revision);
        Assert.Equal(DemoProfile.Normal, state.Profile);
        Assert.Equal(ProtectionMode.Protected, state.ProtectionMode);
        Assert.Null(state.ProtectionExpiresAt);
        Assert.Equal("HD-042", ticket.TicketId);
        Assert.Equal("Outlook does not start", ticket.Title);
        Assert.Equal("The application returns an error on startup.", ticket.Description);
        Assert.Equal(TicketPriority.Low, ticket.Priority);
        Assert.Equal(TicketStatus.Open, ticket.Status);
        Assert.Equal(1, ticket.Revision);
        Assert.Equal(new DateTimeOffset(2026, 11, 25, 7, 0, 0, TimeSpan.Zero), ticket.UpdatedAt);
        Assert.Empty(ticket.Comments);
        Assert.Empty(state.History[ticket.TicketId]);
        Assert.Empty(state.Approvals);
        Assert.Empty(state.Audit);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ticket, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal("LOW", json.RootElement.GetProperty("priority").GetString());
        Assert.Equal("OPEN", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void CommitAdvancesRevisionsWithoutChangingEarlierSnapshotsOrFixtures()
    {
        var store = CreateStore();
        var before = store.GetSnapshot();
        var result = store.TryCommit(before.Version, state => ChangePriority(state, TicketPriority.Critical));

        Assert.True(result.Success);
        Assert.Equal(before.Revision + 1, result.Snapshot.Revision);
        Assert.Equal(before.RunId, result.Snapshot.RunId);
        Assert.Equal(2, result.Snapshot.Tickets["HD-042"].Revision);
        Assert.Equal(Now, result.Snapshot.Tickets["HD-042"].UpdatedAt);
        Assert.Equal(TicketPriority.Critical, result.Snapshot.Tickets["HD-042"].Priority);
        Assert.Equal(TicketPriority.Low, before.Tickets["HD-042"].Priority);
        Assert.Empty(before.History["HD-042"]);

        var detached = result.Snapshot with { Tickets = result.Snapshot.Tickets.Clear() };
        Assert.Empty(detached.Tickets);
        Assert.Single(store.GetSnapshot().Tickets);
        Assert.Equal(TicketPriority.Low, CreateStore().GetSnapshot().Tickets["HD-042"].Priority);
    }

    [Fact]
    public void ResetRestoresTheWholeBaselineAndCreatesOnlyANewRunAuditEvent()
    {
        var store = CreateStore();
        var baseline = store.GetSnapshot();
        var approval = new Approval(Guid.NewGuid(), baseline.RunId, "HD-042", TicketPriority.High, "synthetic-client", Now, Now.AddMinutes(1));
        var dirty = store.TryCommit(baseline.Version, state => ChangePriority(state, TicketPriority.Critical) with
        {
            Profile = DemoProfile.ToolPoisoning,
            ProtectionMode = ProtectionMode.PermissiveSimulation,
            ProtectionExpiresAt = Now.AddMinutes(5),
            Approvals = state.Approvals.Add(approval.Id, approval),
            Audit = [new(7, state.RunId, Now, "synthetic-change", EventSource.Mcp,
                AuditEventType.WriteApplied, DemoProfile.ToolPoisoning, ProtectionMode.PermissiveSimulation)]
        }).Snapshot;

        var result = store.TryReset(dirty.Version);
        var reset = result.Snapshot;

        Assert.True(result.Success);
        Assert.NotEqual(dirty.RunId, reset.RunId);
        Assert.Equal(dirty.Revision + 1, reset.Revision);
        Assert.Equal(DemoProfile.Normal, reset.Profile);
        Assert.Equal(ProtectionMode.Protected, reset.ProtectionMode);
        Assert.Null(reset.ProtectionExpiresAt);
        Assert.Equal(baseline.Tickets["HD-042"], reset.Tickets["HD-042"]);
        Assert.Empty(reset.History["HD-042"]);
        Assert.Empty(reset.Approvals);
        var resetEvent = Assert.Single(reset.Audit);
        Assert.Equal(AuditEventType.RunReset, resetEvent.EventType);
        Assert.Equal(reset.RunId, resetEvent.RunId);
        Assert.Equal(8, resetEvent.Sequence);
        Assert.Equal(Now, resetEvent.TimestampUtc);
        Assert.Single(dirty.Approvals);
        Assert.Single(dirty.History["HD-042"]);

        var next = store.TryReset(reset.Version).Snapshot;
        Assert.NotEqual(reset.RunId, next.RunId);
        Assert.Equal(reset.Revision + 1, next.Revision);
        Assert.Equal(9, Assert.Single(next.Audit).Sequence);
    }

    [Fact]
    public async Task OperationStartedBeforeResetCannotCommitIntoTheNewRun()
    {
        var store = CreateStore();
        var started = new TaskCompletionSource<StateVersion>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transitionCalled = false;
        var operation = Task.Run(async () =>
        {
            var expected = store.GetSnapshot().Version;
            started.SetResult(expected);
            await resume.Task;
            return store.TryCommit(expected, state =>
            {
                transitionCalled = true;
                return ChangePriority(state, TicketPriority.Critical);
            });
        });

        var oldVersion = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        StateCommitResult reset;
        try
        {
            reset = store.TryReset(oldVersion);
        }
        finally
        {
            resume.SetResult();
        }
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(reset.Success);
        Assert.False(result.Success);
        Assert.Equal(DemoErrorCode.StaleRun, result.Error);
        Assert.False(transitionCalled);
        Assert.Same(reset.Snapshot, store.GetSnapshot());
        Assert.Equal(TicketPriority.Low, result.Snapshot.Tickets["HD-042"].Priority);
        Assert.Empty(result.Snapshot.History["HD-042"]);
    }

    [Fact]
    public async Task ConcurrentCommitsWithTheSameVersionHaveOnlyOneWinner()
    {
        var store = CreateStore();
        var expected = store.GetSnapshot().Version;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await release.Task;
            return store.TryCommit(expected, state => ChangePriority(state, TicketPriority.High));
        })).ToArray();

        release.SetResult();
        var results = await Task.WhenAll(operations).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(results, result => result.Success);
        Assert.Equal(7, results.Count(result => result.Error == DemoErrorCode.Conflict));
        Assert.Equal(2, store.GetSnapshot().Revision);
        Assert.Single(store.GetSnapshot().History["HD-042"]);
    }

    [Fact]
    public void StaleResetDoesNotDiscardNewerState()
    {
        var store = CreateStore();
        var before = store.GetSnapshot();
        var updated = store.TryCommit(before.Version, state => ChangePriority(state, TicketPriority.High));
        var conflict = store.TryReset(before.Version);

        Assert.Equal(DemoErrorCode.Conflict, conflict.Error);
        Assert.Same(updated.Snapshot, store.GetSnapshot());

        var reset = store.TryReset(updated.Snapshot.Version);
        var stale = store.TryReset(updated.Snapshot.Version);
        Assert.Equal(DemoErrorCode.StaleRun, stale.Error);
        Assert.Same(reset.Snapshot, store.GetSnapshot());
    }

    [Fact]
    public void FailedTransitionLeavesAllStateUnchanged()
    {
        var store = CreateStore();
        var before = store.GetSnapshot();

        Assert.Throws<InvalidOperationException>(() => store.TryCommit(before.Version, state =>
        {
            _ = ChangePriority(state, TicketPriority.Critical);
            throw new InvalidOperationException("Synthetic transition failure.");
        }));
        Assert.Same(before, store.GetSnapshot());
    }

    [Theory]
    [InlineData("new-ticket")]
    [InlineData("title")]
    [InlineData("comments")]
    [InlineData("revision")]
    [InlineData("run")]
    public void InvalidOrOutOfScopeTransitionsCannotCommit(string change)
    {
        var store = CreateStore();
        var before = store.GetSnapshot();

        Assert.Throws<InvalidOperationException>(() => store.TryCommit(before.Version, state =>
        {
            var ticket = state.Tickets["HD-042"];
            return change switch
            {
                "new-ticket" => state with { Tickets = state.Tickets.Add("HD-043", ticket with { TicketId = "HD-043" }) },
                "title" => state with { Tickets = state.Tickets.SetItem(ticket.TicketId, ticket with { Title = "Synthetic replacement" }) },
                "comments" => state with { Tickets = state.Tickets.SetItem(ticket.TicketId, ticket with
                {
                    Comments = [new("Synthetic author", "Synthetic comment", Now)]
                }) },
                "revision" => state with { Tickets = state.Tickets.SetItem(ticket.TicketId, ticket with { Priority = TicketPriority.High }) },
                "run" => state with { RunId = Guid.NewGuid() },
                _ => throw new ArgumentException("Unknown test case.", nameof(change))
            };
        }));
        Assert.Same(before, store.GetSnapshot());
    }

    private static DemoState ChangePriority(DemoState state, TicketPriority priority)
    {
        var previous = state.Tickets["HD-042"];
        var ticket = previous with { Priority = priority, Revision = previous.Revision + 1, UpdatedAt = Now };
        var history = new TicketHistoryEntry(previous.Priority, priority, Now, EventSource.Mcp, "synthetic-change");
        return state with
        {
            Tickets = state.Tickets.SetItem(ticket.TicketId, ticket),
            History = state.History.SetItem(ticket.TicketId, state.History[ticket.TicketId].Add(history))
        };
    }

    private static DemoStateStore CreateStore()
    {
        var environment = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = AppContext.BaseDirectory
        }).Environment;
        return new(new TicketFixtureCatalog(environment), new FixedTimeProvider());
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
