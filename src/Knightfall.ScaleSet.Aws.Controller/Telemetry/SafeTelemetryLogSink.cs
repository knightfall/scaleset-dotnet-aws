using System.Globalization;
using Knightfall.ScaleSet.Aws.Controller.Lifecycle;
using Knightfall.ScaleSet.Aws.GitHub;
using Serilog;
using Serilog.Configuration;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Json;
using Serilog.Parsing;

namespace Knightfall.ScaleSet.Aws.Controller.Telemetry;

internal sealed class SafeTelemetryLogSink(TelemetryPrivacy privacy, TelemetryExportState state, ILogEventSink? console,
    CancellationToken deadline) : ILogEventSink, IDisposable
{
    internal const int PendingLogs = 2_048;
    internal const int LogBatchSize = 128;
    private static readonly MessageTemplate OperationTemplate = new MessageTemplateParser().Parse(TelemetryNames.EventTemplate);
    private static readonly MessageTemplate DecisionTemplate = new MessageTemplateParser().Parse(TelemetryNames.DecisionTemplate);
    private static readonly MessageTemplate OtherTemplate = new MessageTemplateParser().Parse("Controller diagnostic event");
    private readonly ConsoleTelemetryQueue? _console = console is null ? null : new(console, deadline);
    private ILogEventSink? _remote;
    private int _pending;
    private int _stopped;

    internal static ILogEventSink CreateConsole() =>
        LoggerSinkConfiguration.CreateSink(configuration =>
            configuration.Console(new JsonFormatter(renderMessage: false, formatProvider: CultureInfo.InvariantCulture)));

    internal void SetRemote(ILogEventSink remote) => _remote = remote;

    internal void Release(int records) => Interlocked.Add(ref _pending, -records);

    internal Task<bool> ConsoleCompletion => _console?.Completion ?? Task.FromResult(true);

    internal void Stop()
    {
        Volatile.Write(ref _stopped, 1);
        _console?.Stop();
    }

    public void Emit(LogEvent logEvent)
    {
        if (Volatile.Read(ref _stopped) != 0 || TelemetryPrivacy.Scalar(logEvent, "SourceContext") is not { } category ||
            !TelemetryPrivacy.IsApprovedSource(category))
        {
            return;
        }
        var safeEvent = Sanitize(logEvent, category);
        if (_console?.TryWrite(safeEvent) == false)
        {
            state.ReportConsoleDrop();
        }
        if (_remote is null)
        {
            return;
        }
        if (Interlocked.Increment(ref _pending) > PendingLogs)
        {
            Release(1);
            state.ReportDrop(TelemetrySignal.Logs);
            return;
        }
        _remote.Emit(safeEvent);
    }

    public void Dispose()
    {
        Stop();
        (_remote as IDisposable)?.Dispose();
    }

    private LogEvent Sanitize(LogEvent log, string category)
    {
        var properties = new List<LogEventProperty>(6) { Property("SourceContext", SafeCategory(category)) };
        string? operation = TelemetryPrivacy.Scalar(log, "operation");
        string? outcome = TelemetryPrivacy.Scalar(log, "outcome");
        string? provider = TelemetryPrivacy.Scalar(log, "provider");
        string? profile = privacy.Profile(TelemetryPrivacy.Scalar(log, "profile"), provider);
        string? reason = TelemetryPrivacy.Scalar(log, "reason");
        bool decision = log.MessageTemplate.Text == TelemetryNames.DecisionTemplate && profile is not null && reason is not null;
        // The rotator's direct ILogger consumers retain the existing template. The controller projects it
        // onto the same bounded schema as every other exported operation event.
        bool credentialRejection = category == typeof(GitHubCredentialRotator).FullName && operation == "credential-rotate" &&
            outcome == "rejected" && log.MessageTemplate.Text == TelemetryNames.CredentialRejectionTemplate;
        bool known = (log.MessageTemplate.Text == TelemetryNames.EventTemplate || credentialRejection || decision) && operation is not null && outcome is not null &&
            TelemetryNames.Operations.Contains(operation) && TelemetryNames.Outcomes.Contains(outcome);
        if (known)
        {
            properties.Add(Property("operation", operation!));
            properties.Add(Property("outcome", outcome!));
            if (reason is not null)
            {
                properties.Add(Property("reason", TelemetryNames.Reasons.Contains(reason) ? reason : "other"));
                if (category == typeof(CapturedEcsControllerTaskFenceObserver).FullName && operation == "reconcile" && outcome == "success" &&
                    reason == "predecessor_capture_verified" &&
                    TelemetryPrivacy.Scalar(log, "evidence_reference") is { Length: 16 } reference &&
                    reference.All(static character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
                {
                    properties.Add(Property("evidence_reference", reference));
                }
            }
        }

        if (profile is not null)
        {
            properties.Add(Property("profile", profile));
            properties.Add(Property("provider", provider!));
        }
        var template = (known, decision) switch
        {
            (true, true) => DecisionTemplate,
            (true, false) => OperationTemplate,
            _ => OtherTemplate,
        };
        return new LogEvent(log.Timestamp.ToUniversalTime(), log.Level, null, template, properties,
            log.TraceId.GetValueOrDefault(), log.SpanId.GetValueOrDefault());
    }

    private static string SafeCategory(string category)
    {
        foreach (string component in TelemetryNames.Components)
        {
            if (category == component || category.StartsWith(component + ".", StringComparison.Ordinal))
            {
                return component;
            }
        }
        return category.StartsWith(TelemetryNames.Client, StringComparison.Ordinal) ? TelemetryNames.Client : TelemetryNames.Listener;
    }

    private static LogEventProperty Property(string key, string value) => new(key, new ScalarValue(value));
}
