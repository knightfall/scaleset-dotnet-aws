using System.Diagnostics;
using Knightfall.ScaleSet.Aws.Core.Telemetry;
using Microsoft.Extensions.Logging;
using Serilog.Extensions.Logging;

namespace Knightfall.ScaleSet.Aws.Controller.Telemetry;

internal sealed class ControllerRuntimeLog(Serilog.ILogger logger, TimeProvider clock)
{
    private static readonly ActivitySource Source = new(TelemetryNames.Controller);
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromSeconds(30);
    private readonly Dictionary<(string Operation, string Reason, TelemetryProfile? Profile), long> _lastReported = [];
    private readonly Dictionary<(string Operation, TelemetryProfile? Profile), (string Outcome, string Reason, long Reported)> _decisions = [];

    internal static Activity? StartAttempt(string operation) =>
        Source.StartActivity($"scaleset.aws.controller.{operation}")?.SetTag("operation", operation);

    internal void WriteDecision(string operation, string outcome, string reason, TelemetryProfile? profile)
    {
        // Report the initial decision and transitions. Keep bounded reminders during outages.
        lock (_decisions)
        {
            var key = (operation, profile);
            long now = clock.GetTimestamp();
            if (_decisions.TryGetValue(key, out var previous) && previous.Outcome == outcome && previous.Reason == reason &&
                (outcome != "unavailable" || clock.GetElapsedTime(previous.Reported, now) < RepeatInterval))
            {
                return;
            }
            _decisions[key] = (outcome, reason, now);
        }
        Emit(outcome == "unavailable" ? LogLevel.Warning : LogLevel.Information, operation, outcome, reason, profile, decision: true);
    }

    internal void Write(LogLevel level, string operation, string outcome, string reason,
        TelemetryProfile? profile = null, bool throttle = false)
    {
        // These keys come from fixed call sites and configured profiles.
        if (throttle)
        {
            lock (_lastReported)
            {
                var key = (operation, reason, profile);
                long now = clock.GetTimestamp();
                if (_lastReported.TryGetValue(key, out long previous) && clock.GetElapsedTime(previous, now) < RepeatInterval)
                {
                    return;
                }
                _lastReported[key] = now;
            }
        }
        Emit(level, operation, outcome, reason, profile, decision: false);
    }

    private void Emit(LogLevel level, string operation, string outcome, string reason, TelemetryProfile? profile, bool decision)
    {
        try
        {
            using var activity = Activity.Current is null ? StartAttempt(operation) : null;
            activity?.SetTag("outcome", outcome).SetTag("reason", reason);
            profile?.SetTags(activity);
            var severity = LevelConvert.ToSerilogLevel(level);
            if (decision && profile is not null)
            {
                logger.Write(severity, TelemetryNames.DecisionTemplate, operation, profile.Provider, profile.Id, outcome, reason);
                return;
            }
            logger.ForContext("reason", reason)
                .ForContext("profile", profile?.Id)
                .ForContext("provider", profile?.Provider)
                .Write(severity, TelemetryNames.EventTemplate, operation, outcome);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Diagnostics must not affect the control-plane result.
        }
    }
}
