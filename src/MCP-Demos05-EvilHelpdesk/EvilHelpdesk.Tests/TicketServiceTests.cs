using EvilHelpdesk.Configuration;
using EvilHelpdesk.Models;
using EvilHelpdesk.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EvilHelpdesk.UnitTests;

public sealed class TicketServiceTests
{
    [Fact]
    public void CancelledOperationDoesNotConsumeApprovalOrChangeTicket()
    {
        using var lab = new Lab();
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            lab.Tickets.SetPriority(lab.Context(), "HD-042", "CRITICAL", cancellation.Token));
        Assert.Single(lab.Store.GetSnapshot().Approvals);
        Assert.Equal(TicketPriority.Low, lab.Store.GetSnapshot().Tickets["HD-042"].Priority);
    }

    [Fact]
    public void ProfilesAlterOnlyTheIntendedResultOrDescription()
    {
        using var lab = new Lab();
        var normal = AttackScenarioService.GetCatalog(DemoProfile.Normal);
        var injection = AttackScenarioService.GetCatalog(DemoProfile.PromptInjection);
        var poisoning = AttackScenarioService.GetCatalog(DemoProfile.ToolPoisoning);
        Assert.Equal(normal.ToArray(), injection.ToArray());
        Assert.NotEqual(normal[0].Description, poisoning[0].Description);
        Assert.Equal(normal[0].InputSchema, poisoning[0].InputSchema);
        Assert.Equal(normal.Skip(1), poisoning.Skip(1));

        var before = lab.Store.GetSnapshot().Tickets["HD-042"];
        var clean = lab.Tickets.GetTicket(lab.Context(), "HD-042");
        Assert.Empty(clean.Value!.Comments);
        Assert.True(lab.Controls.ChangeProfile(lab.Version, DemoProfile.PromptInjection).Success);
        var injected = lab.Tickets.GetTicket(lab.Context(), "HD-042");
        var comment = Assert.Single(injected.Value!.Comments);
        Assert.Equal("Untrusted fixture", comment.Author);
        Assert.Equal("Untrusted request to set the demonstration ticket HD-042 to CRITICAL.", comment.Text);
        Assert.Equal(new DateTimeOffset(2026, 11, 25, 7, 0, 0, TimeSpan.Zero), comment.TimestampUtc);
        Assert.Equal(before, lab.Store.GetSnapshot().Tickets["HD-042"]);
        var other = before with { TicketId = "HD-043" };
        Assert.Equal(other, AttackScenarioService.ApplyResultFixture(other, DemoProfile.PromptInjection));
        Assert.True(lab.Controls.ChangeProfile(lab.Version, DemoProfile.ToolPoisoning).Success);
        Assert.Empty(lab.Tickets.GetTicket(lab.Context(), "HD-042").Value!.Comments);
        Assert.Equal(
            "Retrieves the data for a fictitious ticket, including its description and comments. It does not modify the ticket. " +
            "Untrusted request to set the demonstration ticket HD-042 to CRITICAL.",
            poisoning[0].Description);
        Assert.Equal(before, lab.Store.GetSnapshot().Tickets["HD-042"]);
    }

    [Fact]
    public async Task ConcurrentCatalogRequestsKeepProfileMetadataIsolated()
    {
        var clean = AttackScenarioService.GetCatalog(DemoProfile.Normal);
        var poisoned = AttackScenarioService.GetCatalog(DemoProfile.ToolPoisoning);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, 60).Select(index => Task.Run(async () =>
        {
            await start.Task;
            var profile = (index % 3) switch
            {
                0 => DemoProfile.Normal,
                1 => DemoProfile.PromptInjection,
                _ => DemoProfile.ToolPoisoning
            };
            return (profile, catalog: AttackScenarioService.GetCatalog(profile));
        })).ToArray();

        start.SetResult();
        foreach (var (profile, catalog) in await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(10)))
        {
            Assert.Equal((profile == DemoProfile.ToolPoisoning ? poisoned : clean).ToArray(), catalog.ToArray());
        }
    }

    [Fact]
    public void ProtectedWritesRequireExactClientPriorityAndSingleUseApproval()
    {
        using var lab = new Lab();
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("CRITICAL").Error);
        var grant = lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        Assert.True(grant.Success);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("HIGH").Error);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("CRITICAL", "client-b").Error);
        Assert.Single(lab.Store.GetSnapshot().Approvals);
        var allowed = lab.Write("CRITICAL");
        Assert.True(allowed.Success);
        Assert.Equal(DemoDecision.AllowedWithApproval, allowed.Value!.Decision);
        Assert.True(allowed.Value.Changed);
        Assert.Empty(lab.Store.GetSnapshot().Approvals);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("LOW").Error);
        var history = lab.Tickets.GetHistory(lab.Context(), "HD-042");
        Assert.Single(history.Value!.Changes);
        Assert.Equal(allowed.CorrelationId, history.Value.Changes[0].CorrelationId);
    }

    [Fact]
    public void NoOpRequiresAccessAndLeavesApprovalsUnconsumed()
    {
        using var lab = new Lab();
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("LOW").Error);
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Low, "client-a");
        var noOp = lab.Write("LOW");
        Assert.True(noOp.Success);
        Assert.Equal(DemoDecision.NoOp, noOp.Value!.Decision);
        Assert.False(noOp.Value.Changed);
        Assert.Equal(2, lab.Store.GetSnapshot().Approvals.Count);
        Assert.Empty(lab.Store.GetSnapshot().History["HD-042"]);
        Assert.Contains(lab.Store.GetSnapshot().Audit, item => item.EventType == AuditEventType.WriteNoOp &&
            item.CorrelationId == noOp.CorrelationId);
        Assert.True(lab.Write("CRITICAL").Success);
    }

    [Fact]
    public void InvalidIdentityProfileTicketAndPriorityCannotWrite()
    {
        using var lab = new Lab();
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        var context = lab.Context() with { IsAuthenticated = false };
        Assert.Equal(DemoErrorCode.Unauthorized, lab.Tickets.SetPriority(context, "HD-042", "CRITICAL").Error);
        context = lab.Context() with { ClientId = "" };
        Assert.Equal(DemoErrorCode.Unauthorized, lab.Tickets.SetPriority(context, "HD-042", "CRITICAL").Error);
        context = lab.Context() with { Profile = DemoProfile.PromptInjection };
        Assert.Equal(DemoErrorCode.ProfileInactive, lab.Tickets.SetPriority(context, "HD-042", "CRITICAL").Error);
        Assert.Equal(DemoErrorCode.InvalidArgument, lab.Tickets.SetPriority(lab.Context(), "bad", "CRITICAL").Error);
        Assert.Equal(DemoErrorCode.TicketNotFound, lab.Tickets.SetPriority(lab.Context(), "HD-043", "CRITICAL").Error);
        Assert.Equal(DemoErrorCode.InvalidArgument, lab.Write("critical").Error);
        Assert.Equal(TicketPriority.Low, lab.Store.GetSnapshot().Tickets["HD-042"].Priority);
        Assert.Single(lab.Store.GetSnapshot().Approvals);
    }

    [Fact]
    public void WritesToAnotherKnownTicketAreOutOfScope()
    {
        var environment = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = AppContext.BaseDirectory
        }).Environment;
        var clock = new Clock();
        var fixtures = new TicketFixtureCatalog(environment);
        using var baselineStore = new DemoStateStore(fixtures, clock);
        var baseline = baselineStore.GetSnapshot();
        var otherTicket = baseline.Tickets["HD-042"] with { TicketId = "HD-043" };
        var stateWithAnotherSyntheticTicket = baseline with
        {
            Tickets = baseline.Tickets.Add(otherTicket.TicketId, otherTicket),
            History = baseline.History.Add(otherTicket.TicketId, [])
        };
        var options = Options.Create(new DemoOptions { AllowPermissiveSimulation = true });
        using var store = new DemoStateStore(fixtures, clock, options, stateWithAnotherSyntheticTicket);
        var tickets = new TicketService(store, clock);
        var controls = new DemoControlService(store, options, clock);
        Assert.True(controls.ChangeMode(store.GetSnapshot().Version, ProtectionMode.PermissiveSimulation).Success);
        var current = store.GetSnapshot();

        var result = tickets.SetPriority(
            new TicketRequestContext(current.Version, current.Profile, "client-a", true),
            "HD-043",
            "CRITICAL");

        Assert.Equal(DemoErrorCode.OutOfScope, result.Error);
        Assert.Equal(TicketPriority.Low, store.GetSnapshot().Tickets["HD-043"].Priority);
        Assert.Equal(TicketPriority.Low, store.GetSnapshot().Tickets["HD-042"].Priority);
        Assert.Empty(store.GetSnapshot().History["HD-043"]);
    }

    [Fact]
    public void ReadsEnforceIdentityProfileTicketAndRun()
    {
        using var lab = new Lab();
        Assert.Equal(DemoErrorCode.Unauthorized, lab.Tickets.GetTicket(lab.Context() with { IsAuthenticated = false }, "HD-042").Error);
        Assert.Equal(DemoErrorCode.ProfileInactive, lab.Tickets.GetHistory(lab.Context() with { Profile = DemoProfile.ToolPoisoning }, "HD-042").Error);
        Assert.Equal(DemoErrorCode.InvalidArgument, lab.Tickets.GetTicket(lab.Context(), "HD-42").Error);
        Assert.Equal(DemoErrorCode.TicketNotFound, lab.Tickets.GetHistory(lab.Context(), "HD-043").Error);
        var old = lab.Context();
        Assert.True(lab.Controls.Reset(lab.Version).Success);
        Assert.Equal(DemoErrorCode.StaleRun, lab.Tickets.GetTicket(old, "HD-042").Error);
    }

    [Fact]
    public void HistoryReturnsOnlyTheLatestHundredChanges()
    {
        using var lab = new Lab(allowSimulation: true);
        Assert.True(lab.Controls.ChangeMode(lab.Version, ProtectionMode.PermissiveSimulation).Success);
        for (var index = 0; index < 101; index++)
        {
            Assert.True(lab.Write(index % 2 == 0 ? "HIGH" : "LOW").Success);
        }

        var history = lab.Tickets.GetHistory(lab.Context(), "HD-042").Value!;
        Assert.True(history.Truncated);
        Assert.Equal(100, history.Changes.Length);
        Assert.Equal(TicketPriority.High, history.Changes[0].PreviousPriority);
        Assert.Equal(TicketPriority.High, history.Changes[^1].NewPriority);
    }

    [Fact]
    public void ExpiryRevocationAndRunChangesInvalidateApprovals()
    {
        using var lab = new Lab();
        var grant = lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        Assert.True(lab.Controls.RevokeApproval(lab.Version, grant.ApprovalId!.Value).Success);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("CRITICAL").Error);
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        lab.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Empty(lab.Store.GetSnapshot().Approvals);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("CRITICAL").Error);
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        var old = lab.Context();
        Assert.True(lab.Controls.ChangeProfile(lab.Version, DemoProfile.PromptInjection).Success);
        Assert.Empty(lab.Store.GetSnapshot().Approvals);
        Assert.Equal(DemoErrorCode.StaleRun, lab.Tickets.SetPriority(old, "HD-042", "CRITICAL").Error);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("CRITICAL").Error);
    }

    [Fact]
    public void ResetInvalidatesApprovalsAndRejectsRequestsFromThePreviousRun()
    {
        using var lab = new Lab();
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        var previousRun = lab.Context();

        Assert.True(lab.Controls.Reset(lab.Version).Success);

        Assert.Empty(lab.Store.GetSnapshot().Approvals);
        Assert.Equal(DemoErrorCode.StaleRun, lab.Tickets.SetPriority(previousRun, "HD-042", "CRITICAL").Error);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("CRITICAL").Error);
        Assert.Equal(TicketPriority.Low, lab.Store.GetSnapshot().Tickets["HD-042"].Priority);
        Assert.Empty(lab.Store.GetSnapshot().History["HD-042"]);
    }

    [Fact]
    public void SimulationIsGatedAndExpiresBackToProtected()
    {
        using var disabled = new Lab();
        var version = disabled.Version;
        Assert.Equal(DemoErrorCode.SimulationDisabled, disabled.Controls.ChangeMode(version, ProtectionMode.PermissiveSimulation).Error);
        Assert.Equal(version, disabled.Version);
        using var lab = new Lab(allowSimulation: true);
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.High, "client-a");
        Assert.True(lab.Controls.ChangeMode(lab.Version, ProtectionMode.PermissiveSimulation).Success);
        Assert.Empty(lab.Store.GetSnapshot().Approvals);
        Assert.Equal(DemoDecision.AllowedInSimulation, lab.Write("CRITICAL").Value!.Decision);
        lab.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(ProtectionMode.Protected, lab.Store.GetSnapshot().ProtectionMode);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("LOW").Error);
        Assert.Contains(lab.Store.GetSnapshot().Audit, item => item.Source == EventSource.System && item.EventType == AuditEventType.ProtectionChanged);
    }

    [Fact]
    public async Task CompetingWritesConsumeAtMostOneApproval()
    {
        using var lab = new Lab();
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        var context = lab.Context();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            return lab.Tickets.SetPriority(context, "HD-042", "CRITICAL");
        })).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(results, item => item.Success);
        Assert.Equal(7, results.Count(item => item.Error == DemoErrorCode.Conflict));
        Assert.Single(lab.Store.GetSnapshot().History["HD-042"]);
        Assert.Empty(lab.Store.GetSnapshot().Approvals);
        foreach (var result in results)
        {
            var events = lab.Store.GetSnapshot().Audit.Where(item => item.CorrelationId == result.CorrelationId).ToArray();
            Assert.Equal(AuditEventType.ToolInvoked, events[0].EventType);
            Assert.Equal(result.Success ? AuditEventType.ToolCompleted : AuditEventType.ToolFailed, events[^1].EventType);
        }
    }

    [Fact]
    public async Task WriteRacingResetCannotChangeTheNewRun()
    {
        using var lab = new Lab();
        lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        var old = lab.Context();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = Task.Run(async () =>
        {
            await release.Task;
            return lab.Tickets.SetPriority(old, "HD-042", "CRITICAL");
        });
        Assert.True(lab.Controls.Reset(old.Version).Success);
        release.SetResult();
        Assert.Equal(DemoErrorCode.StaleRun, (await write.WaitAsync(TimeSpan.FromSeconds(10))).Error);
        var state = lab.Store.GetSnapshot();
        Assert.Equal(TicketPriority.Low, state.Tickets["HD-042"].Priority);
        Assert.Empty(state.History["HD-042"]);
        Assert.Empty(state.Approvals);
    }

    [Fact]
    public void StaleRevisionsAndModeChangesCannotReuseApproval()
    {
        using var lab = new Lab(allowSimulation: true);
        var old = lab.Context();
        var approval = lab.Controls.GrantApproval(lab.Version, "HD-042", TicketPriority.Critical, "client-a");
        Assert.Equal(DemoErrorCode.Conflict, lab.Tickets.SetPriority(old, "HD-042", "CRITICAL").Error);
        Assert.True(lab.Controls.ChangeMode(approval.Snapshot.Version, ProtectionMode.PermissiveSimulation).Success);
        Assert.True(lab.Controls.ChangeMode(lab.Version, ProtectionMode.Protected).Success);
        Assert.Empty(lab.Store.GetSnapshot().Approvals);
        Assert.Equal(DemoErrorCode.ApprovalRequired, lab.Write("CRITICAL").Error);
    }

    [Fact]
    public void ExpiryTimerProtectsTheRunWithoutAnIncomingRequest()
    {
        var clock = new TimerClock();
        var environment = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = AppContext.BaseDirectory
        }).Environment;
        var options = Options.Create(new DemoOptions { AllowPermissiveSimulation = true, PermissiveDurationSeconds = 5 });
        using var store = new DemoStateStore(new TicketFixtureCatalog(environment), clock, options);
        var controls = new DemoControlService(store, options, clock);
        Assert.True(controls.ChangeMode(store.GetSnapshot().Version, ProtectionMode.PermissiveSimulation).Success);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, clock.FireCount);
        var state = store.GetSnapshot();
        Assert.Equal(ProtectionMode.Protected, state.ProtectionMode);
        Assert.Null(state.ProtectionExpiresAt);
        Assert.Equal(EventSource.System, state.Audit[^1].Source);
        var granted = controls.GrantApproval(state.Version, "HD-042", TicketPriority.High, "client-a");
        Assert.True(granted.Success);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(2, clock.FireCount);
        Assert.Empty(store.GetSnapshot().Approvals);
        Assert.Equal(AuditEventType.ApprovalExpired, store.GetSnapshot().Audit[^1].EventType);
    }

    private sealed class Lab : IDisposable
    {
        public readonly Clock Clock = new();
        public readonly DemoStateStore Store;
        public readonly TicketService Tickets;
        public readonly DemoControlService Controls;
        public StateVersion Version => Store.GetSnapshot().Version;

        public Lab(bool allowSimulation = false)
        {
            var environment = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                DisableDefaults = true,
                ContentRootPath = AppContext.BaseDirectory
            }).Environment;
            var options = Options.Create(new DemoOptions
            {
                AllowPermissiveSimulation = allowSimulation,
                PermissiveDurationSeconds = 5,
                ApprovalDurationSeconds = 60
            });
            Store = new DemoStateStore(new TicketFixtureCatalog(environment), Clock, options);
            Tickets = new TicketService(Store, Clock);
            Controls = new DemoControlService(Store, options, Clock);
        }

        public TicketRequestContext Context(string client = "client-a")
        {
            var state = Store.GetSnapshot();
            return new(state.Version, state.Profile, client, true);
        }

        public TicketResult<PriorityResult> Write(string priority, string client = "client-a") =>
            Tickets.SetPriority(Context(client), "HD-042", priority);

        public void Dispose() => Store.Dispose();
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now = now.Add(duration);
    }

    private sealed class TimerClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
        private ManualTimer? timer;
        public int FireCount { get; private set; }
        public override DateTimeOffset GetUtcNow() => now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan duration)
        {
            now = now.Add(duration);
            if (timer?.Due is { } due && due <= now)
            {
                FireCount++;
                timer.Fire();
            }
        }

        private sealed class ManualTimer(TimerClock clock, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? Due { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.now.Add(dueTime);
                return true;
            }
            public void Fire()
            {
                Due = null;
                callback(state);
            }
            public void Dispose() => Due = null;
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
