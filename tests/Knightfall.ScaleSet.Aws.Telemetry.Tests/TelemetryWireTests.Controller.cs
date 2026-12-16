using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Knightfall.ScaleSet.Aws.Controller.Telemetry;
using Xunit;

namespace Knightfall.ScaleSet.Aws.Telemetry.Tests;

public sealed partial class TelemetryWireTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnvironmentAloneExportsCorrelatedDryRunDecisionsWithoutPollutingTheReport(bool grpc)
    {
        var token = TestContext.Current.CancellationToken;
        await using var receiver = await OtlpLoopback.StartAsync(grpc, respond: null, token);
        var start = DryRunStartInfo(receiver.Url, grpc);
        start.Environment["OTEL_TRACES_SAMPLER"] = "always_on";
        start.Environment["OTEL_LOGS_EXPORTER"] = "otlp";
        start.Environment["OTEL_METRICS_EXPORTER"] = "otlp";
        start.Environment["OTEL_TRACES_EXPORTER"] = "otlp";
        string output = await RunControllerAsync(start, token);
        using var report = JsonDocument.Parse(output);
        Assert.Equal("RunnerDryRunReport", report.RootElement.GetProperty("kind").GetString());
        var profiles = report.RootElement.GetProperty("profiles");
        Assert.Equal(4, profiles.GetArrayLength());
        Assert.DoesNotContain(Secret, output, StringComparison.Ordinal);

        var requests = receiver.Requests;
        Assert.All(requests, request =>
        {
            Assert.Equal("Bearer " + Secret, request.Authorization);
            Assert.DoesNotContain(Secret, Encoding.UTF8.GetString(request.Payload()), StringComparison.Ordinal);
        });
        var resources = requests.SelectMany(request => new OtlpMessage(request.Payload()).Messages(1)).ToArray();
        Assert.NotEmpty(resources);
        var expected = Attributes(resources[0]);
        Assert.All(resources, resource => Assert.Equal(expected, Attributes(resource)));
        var attributes = resources[0].Message(1).StringAttributes(1);
        Assert.Equal("controller-fixture", attributes["service.name"]);
        Assert.Equal("testing", attributes["deployment.environment.name"]);
        Assert.Equal("engineering-dev", attributes["scaleset.deployment.name"]);

        var spans = Records("traces");
        var root = Assert.Single(spans, span => span.Text(5) == "scaleset.aws.controller.dry_run");
        Assert.Equal("read-only", root.StringAttributes(9)["outcome"]);
        var logs = Records("logs");
        var durations = Records("metrics").Where(metric => metric.Text(1) == "scaleset.aws.reconcile.duration")
            .SelectMany(metric => metric.Message(9).Messages(1)).Select(point => point.StringAttributes(9)).ToArray();
        Assert.Equal(profiles.GetArrayLength(), logs.Length);
        foreach (var profile in profiles.EnumerateArray())
        {
            string id = profile.GetProperty("profileId").GetString()!;
            string provider = profile.GetProperty("provisioner").GetString()!;
            var reconcile = Assert.Single(spans, span => span.Text(5) == "scaleset.aws.reconcile.dry_run" &&
                span.StringAttributes(9)["profile"] == id);
            var plan = Assert.Single(spans, span => span.Text(5) == "scaleset.aws.plan.capacity" &&
                span.StringAttributes(9)["profile"] == id);
            Assert.Equal(root.Bytes(1), reconcile.Bytes(1));
            Assert.Equal(root.Bytes(2), reconcile.Bytes(4));
            Assert.Equal(reconcile.Bytes(2), plan.Bytes(4));
            Assert.Equal("demand_unavailable", plan.StringAttributes(9)["reason"]);
            var log = Assert.Single(logs, entry => entry.StringAttributes(6)["profile"] == id);
            Assert.Equal(TelemetryNames.DecisionTemplate, log.Message(5).Text(1));
            Assert.Equal(ExpectedDecisionAttributes, log.AttributeNames(6).Order(StringComparer.Ordinal));
            Assert.Equal(root.Bytes(1), log.Bytes(9));
            Assert.Equal(root.Bytes(2), log.Bytes(10));
            var metric = Assert.Single(durations, point => point["profile"] == id);
            foreach (var tags in new[] { log.StringAttributes(6), reconcile.StringAttributes(9), metric })
            {
                Assert.Equal(provider, tags["provider"]);
                Assert.Equal("dry_run", tags["operation"]);
                Assert.Equal("unknown", tags["outcome"]);
                Assert.Equal("demand_unavailable", tags["reason"]);
            }
        }

        OtlpMessage[] Records(string signal) => requests.Where(request => IsSignal(request, signal))
            .SelectMany(request => new OtlpMessage(request.Payload()).Messages(1))
            .SelectMany(resource => resource.Messages(2)).SelectMany(scope => scope.Messages(2)).ToArray();
    }

    [Theory]
    [InlineData("always_off", "otlp", true)]
    [InlineData("always_on", "none", false)]
    public async Task SamplingAndExporterOptOutLeaveMetricsIndependent(string sampler, string exporter, bool expectLogs)
    {
        var token = TestContext.Current.CancellationToken;
        await using var receiver = await OtlpLoopback.StartAsync(grpc: false, respond: null, token);
        var start = DryRunStartInfo(receiver.Url, grpc: false);
        start.Environment["OTEL_TRACES_SAMPLER"] = sampler;
        start.Environment["OTEL_TRACES_EXPORTER"] = exporter;
        start.Environment["OTEL_LOGS_EXPORTER"] = exporter;
        _ = await RunControllerAsync(start, token);
        Assert.DoesNotContain(receiver.Requests, request => IsSignal(request, "traces"));
        Assert.Equal(expectLogs, receiver.Requests.Any(request => IsSignal(request, "logs")));
        Assert.Contains(receiver.Requests, request => IsSignal(request, "metrics"));
    }

    private static readonly string[] ExpectedDecisionAttributes = ["operation", "outcome", "profile", "provider", "reason"];

    private static ProcessStartInfo DryRunStartInfo(string endpoint, bool grpc)
    {
        var start = ControllerStartInfo();
        start.Environment["OTEL_EXPORTER_OTLP_ENDPOINT"] = endpoint;
        start.Environment["OTEL_EXPORTER_OTLP_PROTOCOL"] = grpc ? "grpc" : "http/protobuf";
        start.Environment["OTEL_EXPORTER_OTLP_HEADERS"] = "authorization=Bearer%20" + Secret;
        start.Environment["OTEL_SERVICE_NAME"] = "controller-fixture";
        start.Environment["OTEL_RESOURCE_ATTRIBUTES"] = "deployment.environment.name=testing";
        start.ArgumentList.Add("reconcile");
        start.ArgumentList.Add("--config");
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "mixed.json"));
        start.ArgumentList.Add("--dry-run");
        start.ArgumentList.Add("--once");
        return start;
    }
}
