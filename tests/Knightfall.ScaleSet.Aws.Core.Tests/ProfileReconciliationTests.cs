using System.Threading.Channels;
using Knightfall.ScaleSet.Aws.Controller.Runtime;
using Knightfall.ScaleSet.Aws.Controller.Telemetry;
using Knightfall.ScaleSet.Aws.Core.Catalog;
using Knightfall.ScaleSet.Aws.Core.Configuration;
using Knightfall.ScaleSet.Aws.Core.Planning;
using Xunit;

namespace Knightfall.ScaleSet.Aws.Core.Tests;

public sealed class ProfileReconciliationTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    [Fact]
    public void ReadinessExplainsMissingEvidenceAndDistinguishesZeroFromUnknownHeadroom()
    {
        var profile = RuntimeConfigurationLoader.Load(ConfigurationFixtures.Runtime(ConfigurationFixtures.Mixed)).Profiles[0];
        var clock = new TestClock();
        var now = clock.GetUtcNow();
        var current = CapacityPlanner.Plan(profile, new DemandSample(now, 2), new InventorySample(now, true, 4, 0, []), clock);
        var unknown = current with { DemandStatus = ObservationStatus.Unknown, InventoryStatus = ObservationStatus.Unknown, BackendLaunchHeadroom = null };

        Assert.Equal((true, "profile_current"), Assess(current));
        Assert.Equal((false, "demand_unavailable"), Assess(unknown));
        Assert.Equal((false, "inventory_unavailable"), Assess(current with { InventoryStatus = ObservationStatus.Stale }));
        Assert.Equal((false, "headroom_unavailable"), Assess(current with { BackendLaunchHeadroom = null }));
        Assert.Equal((false, "binding_unavailable"), Assess(current, bound: false));
        Assert.Equal((false, "cooldown"), Assess(current, coolingDown: true));
        Assert.Equal((false, "listener_storage_rejected"), Assess(current, failure: "listener_storage_rejected"));

        Assert.Equal((true, "profile_current"), Assess(unknown, CatalogProfileState.Draining));
        Assert.Equal((false, "binding_unavailable"), Assess(unknown, CatalogProfileState.Draining, bound: false));
        Assert.Equal((false, "listener_poll_failed"), Assess(unknown, CatalogProfileState.Draining, failure: "listener_poll_failed"));
        Assert.Equal((true, "profile_current"), Assess(unknown, CatalogProfileState.ClosureHeld, bound: false, coolingDown: true));
        foreach (var state in new[] { CatalogProfileState.Active, CatalogProfileState.Draining, CatalogProfileState.ClosureHeld })
        {
            Assert.Equal((false, "effects_unavailable"), Assess(current, state, exact: false));
            Assert.Equal((false, "inventory_incomplete"), Assess(current, state, complete: false));
        }

        static (bool Ready, string Reason) Assess(CapacityPlan plan, CatalogProfileState state = CatalogProfileState.Active,
            bool bound = true, bool exact = true, bool complete = true, string? failure = null, bool coolingDown = false)
        {
            var decision = ControllerProfileReconciler.AssessReadiness(state, bound, plan, exact, complete, failure, coolingDown);
            Assert.Contains(decision.Reason, TelemetryNames.Reasons.AsEnumerable());
            return decision;
        }
    }

    [Fact]
    public async Task AStalledEc2PassDoesNotPreventRepeatedFargatePasses()
    {
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        guard.CancelAfter(TimeSpan.FromSeconds(5));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(guard.Token);
        var clock = new TestClock();
        var ec2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ec2Stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fargateSecondPass = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int fargatePasses = 0;

        var running = ActiveControllerRuntime.RunProfileLoopsAsync(["ec2", "fargate"], ReconcileAsync, Interval, clock, stop.Token);
        await ec2Started.Task.WaitAsync(guard.Token);
        var elapseFargateDelay = await clock.Delays.Reader.ReadAsync(guard.Token);
        Assert.Equal(1, fargatePasses);
        elapseFargateDelay();
        await fargateSecondPass.Task.WaitAsync(guard.Token);
        Assert.False(ec2Stopped.Task.IsCompleted);

        await stop.CancelAsync();
        await running.WaitAsync(guard.Token);
        Assert.True(ec2Stopped.Task.IsCompletedSuccessfully);

        async Task<bool> ReconcileAsync(string profile, CancellationToken token)
        {
            if (profile == "fargate")
            {
                if (Interlocked.Increment(ref fargatePasses) == 2)
                {
                    fargateSecondPass.TrySetResult();
                }
                return true;
            }

            ec2Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return true;
            }
            finally
            {
                ec2Stopped.TrySetResult();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostAuthorityOrAnUnexpectedFaultCancelsAndJoinsOtherProfiles(bool fault)
    {
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        guard.CancelAfter(TimeSpan.FromSeconds(5));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidOperationException("Synthetic reconciliation failure.");
        var running = ActiveControllerRuntime.RunProfileLoopsAsync(["active", "stop"], ReconcileAsync, Interval, TimeProvider.System, guard.Token);
        await canceled.Task.WaitAsync(guard.Token);
        Assert.False(running.IsCompleted);
        release.TrySetResult();

        if (fault)
        {
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => running.WaitAsync(guard.Token)));
        }
        else
        {
            await running.WaitAsync(guard.Token);
        }

        async Task<bool> ReconcileAsync(string profile, CancellationToken token)
        {
            if (profile == "stop")
            {
                await started.Task.WaitAsync(token);
                return fault ? throw failure : false;
            }

            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                canceled.TrySetResult();
                await release.Task.WaitAsync(guard.Token);
            }
            return true;
        }
    }

    [Fact]
    public async Task SharedPassLimitHoldsQueuedProfilesUntilASlotIsReleased()
    {
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        guard.CancelAfter(TimeSpan.FromSeconds(5));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(guard.Token);
        var started = Channel.CreateUnbounded<int>();
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new TestClock();
        var running = ActiveControllerRuntime.RunProfileLoopsAsync([1, 2, 3, 4, 5], ReconcileAsync, Interval, clock, stop.Token);
        for (int expected = 1; expected <= 4; expected++)
        {
            Assert.Equal(expected, await started.Reader.ReadAsync(guard.Token));
        }
        Assert.False(started.Reader.TryRead(out _));

        releaseFirst.TrySetResult();
        Assert.Equal(5, await started.Reader.ReadAsync(guard.Token));
        await stop.CancelAsync();
        await running.WaitAsync(guard.Token);

        async Task<bool> ReconcileAsync(int profile, CancellationToken token)
        {
            Assert.True(started.Writer.TryWrite(profile));
            if (profile == 1)
            {
                await releaseFirst.Task.WaitAsync(token);
            }
            else
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return true;
        }
    }

    private sealed class TestClock : TimeProvider
    {
        internal Channel<Action> Delays { get; } = Channel.CreateUnbounded<Action>();

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Interval, dueTime);
            Assert.True(Delays.Writer.TryWrite(() => callback(state)));
            return System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }
    }
}
