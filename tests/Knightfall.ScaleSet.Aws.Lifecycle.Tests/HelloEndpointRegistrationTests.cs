using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Knightfall.ScaleSet.Aws.Core.Configuration;
using Knightfall.ScaleSet.Aws.Core.Lifecycle;
using Knightfall.ScaleSet.Aws.DynamoDb;
using Knightfall.ScaleSet.Aws.Handoff;
using Knightfall.ScaleSet.Aws.RunnerBootstrap;
using Knightfall.ScaleSet.Aws.SdkContract.Tests.Aws;
using Xunit;
using OneJobBootstrap = Knightfall.ScaleSet.Aws.RunnerBootstrap.RunnerBootstrap;

namespace Knightfall.ScaleSet.Aws.Lifecycle.Tests;

public sealed class HelloEndpointRegistrationTests
{
    private const string Region = "ap-southeast-2";
    private const string Endpoint = "https://exampleid.lambda-url." + Region + ".on.aws/";

    private const string Gateway = "https://abc0123456.execute-api.ap-southeast-2.amazonaws.com/v1/hello";

    [Theory]
    [InlineData(Endpoint)]
    [InlineData("https://abc0123456.execute-api.us-east-1.amazonaws.com/v1/hello")]
    [InlineData("https://abc0123456.execute-api.ap-southeast-2.amazonaws.com/v1/hello?other=1")]
    [InlineData("https://extra.abc0123456.execute-api.ap-southeast-2.amazonaws.com/v1/hello")]
    [InlineData("https://abc0123456.execute-api.ap-southeast-2.amazonaws.com/v2/hello")]
    [InlineData("https://abc0123456.execute-api.ap-southeast-2.amazonaws.com/unsafe/../v1/hello")]
    public void FargateRequiresTheRegionalAdmissionRoute(string endpoint)
    {
        using var http = new HttpClient();
        Assert.Throws<ArgumentException>(() => new HelloEndpointRegistration(http, endpoint, Region,
            new SessionAWSCredentials("fixture", "fixture", "fixture"), TimeProvider.System, RunnerProvisionerType.Fargate));
    }

    [Theory]
    [InlineData(Gateway)]
    [InlineData("http://exampleid.lambda-url.ap-southeast-2.on.aws/")]
    [InlineData("https://exampleid.lambda-url.us-east-1.on.aws/")]
    [InlineData("https://untrusted.exampleid.lambda-url.ap-southeast-2.on.aws/")]
    [InlineData("https://exampleid.lambda-url.ap-southeast-2.on.aws:434/")]
    [InlineData("https://exampleid.lambda-url.ap-southeast-2.on.aws/?ignored=value")]
    public void OnlyAcceptsAnExactRegionalFunctionUrl(string endpoint)
    {
        using var http = new HttpClient();
        Assert.Throws<ArgumentException>(() =>
            new HelloEndpointRegistration(http, endpoint, Region, new SessionAWSCredentials("fixture", "fixture", "fixture"), TimeProvider.System));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task TransientResponsesRetryTheSameSignedHello(HttpStatusCode transient)
    {
        var token = TestContext.Current.CancellationToken;
        using var recipient = JitRecipientKey.Create();
        using var wire = new SigningWire((attempt, _) => Respond(attempt == 1 ? transient : HttpStatusCode.NoContent));
        using var http = new HttpClient(wire);
        var clock = new RetryClock();
        var registration = Registration(http, clock).RegisterAsync(recipient.Hello, token);

        await clock.ExpectBudgetAsync(token);
        await clock.ReleaseRetryAsync(250, token);
        Assert.Equal(LifecycleWriteOutcome.Committed, await registration);
        Assert.Equal(2, wire.Attempts);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(recipient.Hello, BootstrapJson.Options), wire.FirstPayload);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, LifecycleWriteOutcome.Committed)]
    [InlineData(HttpStatusCode.Conflict, LifecycleWriteOutcome.Conflict)]
    [InlineData(HttpStatusCode.Forbidden, LifecycleWriteOutcome.Indeterminate)]
    public async Task FargateWaitsForConfirmationAndResignsOnlyTheSameBody(HttpStatusCode result, LifecycleWriteOutcome expected)
    {
        var token = TestContext.Current.CancellationToken;
        using var key = JitRecipientKey.Create();
        using var wire = new SigningWire((attempt, _) => attempt switch
        {
            1 => Respond(HttpStatusCode.Accepted),
            2 => throw new HttpRequestException(HttpRequestError.ResponseEnded, "lost receipt"),
            _ => Respond(result),
        }, gateway: true);
        using var http = new HttpClient(wire);
        var clock = new RetryClock();
        var registration = new HelloEndpointRegistration(http, Gateway, Region,
            new SessionAWSCredentials("fixture-key", "fixture-secret", "fixture-session"), clock, RunnerProvisionerType.Fargate);
        var receipt = registration.RegisterAsync(key.Hello, token);
        await clock.ExpectBudgetAsync(token);
        Assert.False(receipt.IsCompleted);
        await clock.ReleaseRetryAsync(250, token);
        await clock.ReleaseRetryAsync(500, token);
        Assert.Equal(expected, await receipt);
        Assert.Equal(3, wire.Attempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingReceiptsUseTheRegistrationDeadlineWithoutSpendingTheFailureAllowance(bool deadlineWins)
    {
        var token = TestContext.Current.CancellationToken;
        using var key = JitRecipientKey.Create();
        using var wire = new SigningWire((attempt, _) =>
            Respond(attempt == 9 ? HttpStatusCode.NoContent : HttpStatusCode.Accepted), gateway: true);
        using var http = new HttpClient(wire);
        var clock = new RetryClock();
        var registration = new HelloEndpointRegistration(http, Gateway, Region,
            new SessionAWSCredentials("fixture-key", "fixture-secret", "fixture-session"), clock, RunnerProvisionerType.Fargate);
        var receipt = registration.RegisterAsync(key.Hello, token);
        var deadline = await clock.ExpectBudgetAsync(token);
        foreach (int ceiling in new[] { 250, 500, 1_000, 2_000, 4_000, 4_000, 4_000 })
            await clock.ReleaseRetryAsync(ceiling, token);
        Assert.False(receipt.IsCompleted);
        var retry = await clock.TakeTimerAsync(token);
        if (deadlineWins)
        {
            deadline.Fire();
            Assert.Equal(LifecycleWriteOutcome.Indeterminate, await receipt);
            retry.Fire();
            Assert.Equal(8, wire.Attempts);
        }
        else
        {
            retry.Fire();
            Assert.Equal(LifecycleWriteOutcome.Committed, await receipt);
            Assert.Equal(9, wire.Attempts);
        }
        Assert.False(clock.HasPendingTimer);
    }

    [Fact]
    public async Task LostResponseAfterAcceptanceRetriesTheSameSignedHello()
    {
        var token = TestContext.Current.CancellationToken;
        using var recipient = JitRecipientKey.Create();
        using var wire = new SigningWire((attempt, _) => attempt == 1
            ? throw new HttpRequestException(HttpRequestError.ResponseEnded, "Fixture lost the reply after accepting the request.")
            : Respond(HttpStatusCode.NoContent));
        using var http = new HttpClient(wire);
        var clock = new RetryClock();
        var registration = Registration(http, clock).RegisterAsync(recipient.Hello, token);

        await clock.ExpectBudgetAsync(token);
        await clock.ReleaseRetryAsync(250, token);
        Assert.Equal(LifecycleWriteOutcome.Committed, await registration);
        Assert.Equal(2, wire.Attempts);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotImplemented)]
    public async Task PermanentResponseIsTerminal(HttpStatusCode rejection)
    {
        using var recipient = JitRecipientKey.Create();
        using var wire = new SigningWire((_, _) => Respond(rejection));
        using var http = new HttpClient(wire);
        var clock = new RetryClock();
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(LifecycleWriteOutcome.Conflict, await Registration(http, clock).RegisterAsync(recipient.Hello, token));
        await clock.ExpectBudgetAsync(token);
        Assert.Equal(1, wire.Attempts);
        Assert.False(clock.HasPendingTimer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedRoleOverloadExhaustsOneEc2ReservationWithoutReadingAnOfferOrRegisteringAgain(bool elapsedBudget)
    {
        // The wall clock bounds fixture liveness. Only RetryClock advances the protocol.
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(30));
        var token = watchdog.Token;
        using var wire = new BurstWire(capacity: 16);
        using var http = new HttpClient(wire);
        using var dynamoWire = new AwsWireTransport(_ => throw new InvalidOperationException("Unconfirmed HELLO reached the offer store."));
        using var ddb = new AmazonDynamoDBClient(AwsWireTransport.Credentials, dynamoWire.Configure(new AmazonDynamoDBConfig()));
        var clock = new RetryClock();
        const string resource = "arn:aws:ec2:ap-southeast-2:111122223333:instance/i-0123456789abcdef1";
        const string principal = "AROAFIXTUREROLE000001:i-0123456789abcdef1";
        int spent = 0;
        void CheckReserved() => Assert.Equal(1, Volatile.Read(ref spent));
        OneJobBootstrap Bootstrap() => new(new DynamoDbBootstrapOfferClient(ddb, "fixture-table", principal, resource, clock),
            new RunnerBootstrapTarget("111122223333:ap-southeast-2:fixture", "fixture", "github.com/fixture/repo", 17),
            resource, principal, () => Interlocked.Exchange(ref spent, 1) == 0, new UnexpectedRunner(), clock,
            TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(2), (hello, cancellationToken) =>
            {
                CheckReserved();
                return Registration(http, clock).RegisterAsync(hello, cancellationToken);
            });

        using var peerKey = JitRecipientKey.Create();
        Task<LifecycleWriteOutcome>[] peer = StartPeerOccupyingBroker(http, peerKey.Hello, token);
        LifecycleWriteOutcome[] peerResults;
        try
        {
            await wire.AtCapacity.WaitAsync(token);
            var registration = Bootstrap().RunAsync(token);
            var deadline = await clock.ExpectBudgetAsync(token);
            if (elapsedBudget)
            {
                var retry = await clock.TakeTimerAsync(token);
                deadline.Fire();
                Assert.Equal(RunnerBootstrapOutcome.HelloRejected, await registration.WaitAsync(token));
                retry.Fire();
            }
            else
            {
                foreach (int ceiling in new[] { 250, 500, 1_000, 2_000, 4_000, 4_000 })
                    await clock.ReleaseRetryAsync(ceiling, token);
                Assert.Equal(RunnerBootstrapOutcome.HelloRejected, await registration.WaitAsync(token));
            }
        }
        finally
        {
            wire.ReleaseFirstSends();
            peerResults = await Task.WhenAll(peer).WaitAsync(token);
        }
        Assert.All(peerResults, outcome => Assert.Equal(LifecycleWriteOutcome.Committed, outcome));
        Assert.Single(wire.Accepted);
        Assert.True(wire.Accepted.ContainsKey("peer-profile-session"));
        Assert.Equal(RunnerBootstrapOutcome.AlreadySpent, await Bootstrap().RunAsync(token).WaitAsync(token));
        Assert.Equal(elapsedBudget ? 1 : 7, wire.Throttles);
        Assert.False(clock.HasPendingTimer);
        Assert.Empty(dynamoWire.Requests);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task DeadlineAndCallerCancellationStopSendsAndJitter(bool callerCancels, bool duringRequest, bool gateway)
    {
        var token = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var recipient = JitRecipientKey.Create();
        using var wire = new SigningWire((_, signal) => duringRequest
            ? BlockRequestAsync(signal) : Respond(gateway ? HttpStatusCode.Accepted : HttpStatusCode.TooManyRequests), gateway);
        using var http = new HttpClient(wire);
        var clock = new RetryClock();
        var client = gateway
            ? new HelloEndpointRegistration(http, Gateway, Region,
                new SessionAWSCredentials("fixture-key", "fixture-secret", "fixture-session"), clock, RunnerProvisionerType.Fargate)
            : Registration(http, clock);
        var registration = client.RegisterAsync(recipient.Hello, caller.Token);

        var budget = await clock.ExpectBudgetAsync(token);
        var backoff = duringRequest ? null : await clock.TakeTimerAsync(token);
        Assert.False(registration.IsCompleted);
        if (callerCancels)
        {
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registration);
        }
        else
        {
            budget.Fire();
            Assert.Equal(LifecycleWriteOutcome.Indeterminate, await registration);
        }
        backoff?.Fire();
        Assert.False(clock.HasPendingTimer);
        Assert.Equal(1, wire.Attempts);
    }

    [Fact]
    public async Task ConcurrentBurstReusesAvailableBrokerSlotsAfterThrottle()
    {
        var token = TestContext.Current.CancellationToken;
        using var first = JitRecipientKey.Create();
        using var second = JitRecipientKey.Create();
        using var third = JitRecipientKey.Create();
        using var fourth = JitRecipientKey.Create();
        JitHello[] hellos = [first.Hello, second.Hello, third.Hello, fourth.Hello];
        var clocks = hellos.Select(_ => new RetryClock()).ToArray();
        using var wire = new BurstWire();
        using var http = new HttpClient(wire);
        var tasks = hellos.Select((hello, index) => Registration(http, clocks[index], "profile-session-" + index).RegisterAsync(hello, token)).ToArray();

        for (int index = 0; index < hellos.Length; index++)
        {
            await clocks[index].ExpectBudgetAsync(token);
        }
        Assert.Equal(2, wire.Throttles);
        Assert.Empty(wire.Accepted);
        Assert.All(tasks, task => Assert.False(task.IsCompleted));
        wire.ReleaseFirstSends();
        Assert.Equal(LifecycleWriteOutcome.Committed, await tasks[0]);
        Assert.Equal(LifecycleWriteOutcome.Committed, await tasks[1]);
        for (int index = 2; index < hellos.Length; index++)
        {
            await clocks[index].ReleaseRetryAsync(250, token);
            Assert.Equal(LifecycleWriteOutcome.Committed, await tasks[index]);
        }
        Assert.Equal(2, wire.Throttles);
        Assert.Equal(4, wire.Accepted.Count);
        Assert.Equal(hellos.Select(hello => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(hello, BootstrapJson.Options))))
            .Order(StringComparer.Ordinal), wire.Accepted.Values.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task PeerReplayOccupyingAllSixteenSlotsAllowsBootingProfileToRecoverWithinBudget()
    {
        // The wall clock bounds fixture liveness. Only RetryClock advances the protocol.
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(30));
        var token = watchdog.Token;
        using var peerKey = JitRecipientKey.Create();
        using var bootKey = JitRecipientKey.Create();
        using var wire = new BurstWire(capacity: 16);
        using var http = new HttpClient(wire);
        var peer = StartPeerOccupyingBroker(http, peerKey.Hello, token);
        LifecycleWriteOutcome[] peerResults;
        Task<LifecycleWriteOutcome> boot;
        ScheduledTimer lastRetry;
        try
        {
            await wire.AtCapacity.WaitAsync(token);
            var bootClock = new RetryClock();
            boot = Registration(http, bootClock, "boot-profile-session").RegisterAsync(bootKey.Hello, token);
            await bootClock.ExpectBudgetAsync(token);
            await bootClock.ReleaseRetryAsync(250, token);
            await bootClock.ReleaseRetryAsync(500, token);
            lastRetry = await bootClock.TakeTimerAsync(token);
            Assert.Equal(3, wire.Throttles);
            Assert.Empty(wire.Accepted);
        }
        finally
        {
            wire.ReleaseFirstSends();
            peerResults = await Task.WhenAll(peer).WaitAsync(token);
        }
        Assert.All(peerResults, outcome => Assert.Equal(LifecycleWriteOutcome.Committed, outcome));
        lastRetry.Fire();
        Assert.Equal(LifecycleWriteOutcome.Committed, await boot.WaitAsync(token));
        Assert.Equal(2, wire.Accepted.Count);
        Assert.NotEqual(wire.Accepted["peer-profile-session"], wire.Accepted["boot-profile-session"]);
        var changed = Registration(http, new RetryClock(), "peer-profile-session");
        Assert.Equal(LifecycleWriteOutcome.Conflict, await changed.RegisterAsync(bootKey.Hello, token).WaitAsync(token));
    }

    [Fact]
    public async Task DedicatedBrokerConfirmsImmutableRegistrationWhileAnotherProfileRemainsSaturated()
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(30));
        var token = watchdog.Token;
        using var noisyKey = JitRecipientKey.Create();
        using var otherKey = JitRecipientKey.Create();
        using var busy = new BurstWire(capacity: 16);
        using var isolated = new BurstWire(capacity: 1);
        using var noisyHttp = new HttpClient(busy);
        using var otherHttp = new HttpClient(isolated);
        var pressure = StartPeerOccupyingBroker(noisyHttp, noisyKey.Hello, token);
        var noisyClock = new RetryClock();
        var otherClock = new RetryClock();
        var other = new HelloEndpointRegistration(otherHttp, "https://otherid.lambda-url." + Region + ".on.aws/", Region,
            new SessionAWSCredentials("fixture-key", "fixture-secret", "other-profile-session"), otherClock);
        try
        {
            await busy.AtCapacity.WaitAsync(token);
            var replay = Registration(noisyHttp, noisyClock, "peer-profile-session").RegisterAsync(noisyKey.Hello, token);
            await noisyClock.ExpectBudgetAsync(token);
            var receipt = other.RegisterAsync(otherKey.Hello, token);
            await otherClock.ExpectBudgetAsync(token);
            await isolated.AtCapacity.WaitAsync(token);
            foreach (int ceiling in new[] { 250, 500, 1_000, 2_000, 4_000, 4_000 })
                await noisyClock.ReleaseRetryAsync(ceiling, token);
            Assert.Equal(LifecycleWriteOutcome.Indeterminate, await replay.WaitAsync(token));
            Assert.Equal(7, busy.Throttles);

            isolated.ReleaseFirstSends();
            Assert.Equal(LifecycleWriteOutcome.Committed, await receipt.WaitAsync(token));
            Assert.False(otherClock.HasPendingTimer);
            Assert.Equal(LifecycleWriteOutcome.Committed, await other.RegisterAsync(otherKey.Hello, token));
            Assert.Equal(LifecycleWriteOutcome.Conflict, await other.RegisterAsync(noisyKey.Hello, token));
            Assert.Equal(0, isolated.Throttles);
            Assert.Single(isolated.Accepted);
            Assert.Empty(busy.Accepted);
        }
        finally
        {
            busy.ReleaseFirstSends();
            await Task.WhenAll(pressure).WaitAsync(token);
        }
        Assert.Single(busy.Accepted);
    }

    private static Task<LifecycleWriteOutcome>[] StartPeerOccupyingBroker(HttpClient http, JitHello hello, CancellationToken token) =>
        Enumerable.Range(0, 16).Select(_ => Registration(http, new RetryClock(), "peer-profile-session")
            .RegisterAsync(hello, token)).ToArray();

    private static HelloEndpointRegistration Registration(HttpClient http, TimeProvider clock, string session = "fixture-session") =>
        new(http, Endpoint, Region, new SessionAWSCredentials("fixture-key", "fixture-secret", session), clock);

    private static Task<HttpResponseMessage> Respond(HttpStatusCode code) => Task.FromResult(new HttpResponseMessage(code));

    private static Task<HttpResponseMessage> BlockRequestAsync(CancellationToken token) =>
        new TaskCompletionSource<HttpResponseMessage>().Task.WaitAsync(token);

    private sealed class SigningWire(Func<int, CancellationToken, Task<HttpResponseMessage>> respond, bool gateway = false) : HttpMessageHandler
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public byte[]? FirstPayload { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int attempt = Interlocked.Increment(ref _attempts);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(gateway ? Gateway : Endpoint, request.RequestUri?.AbsoluteUri);
            var content = Assert.IsType<ByteArrayContent>(request.Content);
            Assert.Equal("application/json", content.Headers.ContentType?.MediaType);
            byte[] body = await content.ReadAsByteArrayAsync(cancellationToken);
            FirstPayload ??= body;
            Assert.Equal(FirstPayload, body);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(body)),
                Assert.Single(request.Headers.GetValues("X-Amz-Content-SHA256")));
            Assert.Equal("fixture-session", Assert.Single(request.Headers.GetValues("X-Amz-Security-Token")));
            Assert.Equal("20260102T030405Z", Assert.Single(request.Headers.GetValues("X-Amz-Date")));
            string authorization = Assert.Single(request.Headers.GetValues("Authorization"));
            // Recompute SigV4 independently, including the exact API stage and resource path.
            const string headers = "content-type;host;x-amz-content-sha256;x-amz-date;x-amz-security-token";
            const string date = "20260102T030405Z";
            string service = gateway ? "execute-api" : "lambda";
            var uri = request.RequestUri!;
            string hash = Convert.ToHexStringLower(SHA256.HashData(body));
            string canonical = $"POST\n{uri.AbsolutePath}\n\ncontent-type:application/json\nhost:{uri.Host}\n" +
                $"x-amz-content-sha256:{hash}\nx-amz-date:{date}\nx-amz-security-token:fixture-session\n\n{headers}\n{hash}";
            string scope = $"20260102/{Region}/{service}/aws4_request";
            string toSign = $"AWS4-HMAC-SHA256\n{date}\n{scope}\n" +
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
            byte[] key = "AWS4fixture-secret"u8.ToArray();
            foreach (string part in scope.Split('/'))
                key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
            string signature = Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
            Assert.Equal($"AWS4-HMAC-SHA256 Credential=fixture-key/{scope}, SignedHeaders={headers}, Signature={signature}", authorization);
            return await respond(attempt, cancellationToken);
        }
    }

    private sealed class BurstWire(int capacity = 2) : HttpMessageHandler
    {
        private readonly SemaphoreSlim _slots = new(capacity, capacity);
        private readonly TaskCompletionSource _full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _throttles;

        internal int Throttles => Volatile.Read(ref _throttles);

        internal Task AtCapacity => _full.Task;

        internal ConcurrentDictionary<string, string> Accepted { get; } = new(StringComparer.Ordinal);

        internal void ReleaseFirstSends() => _released.SetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!_slots.Wait(0, cancellationToken))
            {
                Interlocked.Increment(ref _throttles);
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }
            try
            {
                if (_slots.CurrentCount == 0) _full.TrySetResult();
                await _released.Task.WaitAsync(cancellationToken);
                byte[] body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                string session = Assert.Single(request.Headers.GetValues("X-Amz-Security-Token"));
                string digest = Convert.ToHexStringLower(SHA256.HashData(body));
                return new HttpResponseMessage(Accepted.GetOrAdd(session, digest) == digest
                    ? HttpStatusCode.NoContent : HttpStatusCode.Conflict);
            }
            finally
            {
                _slots.Release();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _slots.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class UnexpectedRunner : IOneJobRunner
    {
        public Task<OneJobCompletion> RunAsync(JitPlaintext configuration, string expectedName, Func<long, CancellationToken, Task> ready,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Unconfirmed HELLO started a runner.");
    }

    private sealed class RetryClock : TimeProvider
    {
        private readonly Channel<ScheduledTimer> _scheduled = Channel.CreateUnbounded<ScheduledTimer>();

        internal bool HasPendingTimer => _scheduled.Reader.TryPeek(out _);

        public override DateTimeOffset GetUtcNow() => new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            var timer = new ScheduledTimer(callback, state, dueTime);
            Assert.True(_scheduled.Writer.TryWrite(timer));
            return timer;
        }

        internal Task<ScheduledTimer> TakeTimerAsync(CancellationToken token) =>
            _scheduled.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token);

        internal async Task<ScheduledTimer> ExpectBudgetAsync(CancellationToken token)
        {
            var timer = await TakeTimerAsync(token);
            Assert.Equal(TimeSpan.FromSeconds(25), timer.Delay);
            return timer;
        }

        internal async Task ReleaseRetryAsync(int ceiling, CancellationToken token)
        {
            var timer = await TakeTimerAsync(token);
            Assert.InRange(timer.Delay.TotalMilliseconds, ceiling / 2d, ceiling);
            timer.Fire();
        }
    }

    private sealed class ScheduledTimer(TimerCallback callback, object? state, TimeSpan delay) : ITimer
    {
        private TimerCallback? _callback = callback;

        internal TimeSpan Delay { get; } = delay;

        internal void Fire() => Interlocked.Exchange(ref _callback, null)?.Invoke(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Dispose() => Interlocked.Exchange(ref _callback, null);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
