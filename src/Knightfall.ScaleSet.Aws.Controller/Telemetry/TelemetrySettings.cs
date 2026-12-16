using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using Knightfall.ScaleSet.Aws.Core.Configuration;
using Knightfall.ScaleSet.Aws.Core.Telemetry;

namespace Knightfall.ScaleSet.Aws.Controller.Telemetry;

public sealed class TelemetrySettings
{
    private const string Exporter = "OTEL_EXPORTER_OTLP_";
    private static readonly string InstanceId = Guid.NewGuid().ToString("N");
    private static readonly FrozenSet<string> ReservedHeaders = new[]
    {
        "accept-encoding", "connection", "content-encoding", "content-length", "content-type",
        "expect", "host", "keep-alive", "proxy-authorization", "te", "trailer", "transfer-encoding", "upgrade",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private TelemetrySettings(bool disabled, IReadOnlyDictionary<string, object> attributes, FrozenDictionary<string, string> profiles,
        TelemetryEndpoint? traces, TelemetryEndpoint? metrics, TelemetryEndpoint? logs, TraceSampling sampling, int metricIntervalMilliseconds)
    {
        IsDisabled = disabled;
        ResourceAttributes = attributes;
        Profiles = profiles;
        Traces = traces;
        Metrics = metrics;
        Logs = logs;
        Sampling = sampling;
        MetricIntervalMilliseconds = metricIntervalMilliseconds;
    }

    public bool IsDisabled { get; }
    public IReadOnlyDictionary<string, object> ResourceAttributes { get; }
    internal FrozenDictionary<string, string> Profiles { get; }
    internal TelemetryEndpoint? Traces { get; }
    internal TelemetryEndpoint? Metrics { get; }
    internal TelemetryEndpoint? Logs { get; }
    internal TraceSampling Sampling { get; }
    internal int MetricIntervalMilliseconds { get; }

    public static TelemetrySettings Load(RuntimeConfiguration? runtime = null,
        Func<string, string?>? readEnvironment = null)
    {
        var read = readEnvironment ?? Environment.GetEnvironmentVariable;
        bool disabled = ReadBoolean(read("OTEL_SDK_DISABLED"), "OTEL_SDK_DISABLED");
        var attributes = Resource(read);
        var commonEndpoint = ReadUri(read(Exporter + "ENDPOINT"), Exporter + "ENDPOINT");
        var commonProtocol = ReadProtocol(read(Exporter + "PROTOCOL"), Exporter + "PROTOCOL") ?? TelemetryProtocol.Grpc;
        int commonTimeout = ReadMilliseconds(read(Exporter + "TIMEOUT"), 3_000, minimum: 1, maximum: 5_000, Exporter + "TIMEOUT");
        var commonHeaders = ReadHeaders(read(Exporter + "HEADERS"), Exporter + "HEADERS") ?? FrozenDictionary<string, string>.Empty;
        var common = new CommonSettings(commonEndpoint, commonProtocol, commonTimeout, commonHeaders);
        var traces = ReadEndpoint(read, TelemetrySignal.Traces, common);
        var metrics = ReadEndpoint(read, TelemetrySignal.Metrics, common);
        var logs = ReadEndpoint(read, TelemetrySignal.Logs, common);
        var sampling = ReadSampling(read);
        int interval = ReadMilliseconds(read("OTEL_METRIC_EXPORT_INTERVAL"), 30_000, minimum: 1_000,
            maximum: 3_600_000, "OTEL_METRIC_EXPORT_INTERVAL");
        var settings = new TelemetrySettings(disabled, attributes, FrozenDictionary<string, string>.Empty,
            disabled ? null : traces, disabled ? null : metrics,
            disabled ? null : logs, sampling, interval);
        return runtime is null ? settings : settings.WithRuntimeConfiguration(runtime);
    }

    internal TelemetrySettings WithRuntimeConfiguration(RuntimeConfiguration runtime)
    {
        var attributes = new Dictionary<string, object>(ResourceAttributes, StringComparer.Ordinal)
        {
            ["scaleset.deployment.name"] = runtime.EnvironmentName,
            ["cloud.provider"] = "aws",
            ["cloud.account.id"] = runtime.Aws.Account,
            ["cloud.region"] = runtime.Aws.Region,
        };
        return new TelemetrySettings(IsDisabled, attributes.ToFrozenDictionary(StringComparer.Ordinal), ReadProfiles(runtime),
            Traces, Metrics, Logs, Sampling, MetricIntervalMilliseconds);
    }

    private static TelemetryEndpoint? ReadEndpoint(Func<string, string?> read, TelemetrySignal signal, CommonSettings common)
    {
        string name = signal.ToString().ToUpperInvariant();
        string exporterKey = $"OTEL_{name}_EXPORTER";
        bool export = read(exporterKey)?.Trim().ToLowerInvariant() switch
        {
            null or "" or "otlp" => true,
            "none" => false,
            _ => throw Invalid(exporterKey),
        };
        string prefix = Exporter + name + "_";
        string signalKey = prefix + "ENDPOINT";
        // Never silently reroute a signal or its credentials to a different collector.
        if (!string.IsNullOrEmpty(read(signalKey)))
        {
            throw Invalid(signalKey);
        }

        var protocol = ReadProtocol(read(prefix + "PROTOCOL"), prefix + "PROTOCOL") ?? common.Protocol;
        string timeoutKey = prefix + "TIMEOUT";
        int timeout = ReadMilliseconds(read(timeoutKey), common.Timeout, minimum: 1, maximum: 5_000, timeoutKey);
        var headers = ReadHeaders(read(prefix + "HEADERS"), prefix + "HEADERS") ?? common.Headers;
        if (common.Endpoint is not { } endpoint)
        {
            return null;
        }
        if (headers.Count != 0 && endpoint.Scheme != Uri.UriSchemeHttps && !IsLoopback(endpoint))
        {
            throw Invalid(Exporter + "ENDPOINT");
        }

        var wireEndpoint = AppendPath(endpoint, protocol == TelemetryProtocol.Grpc ? signal.GrpcMethod() : signal.HttpPath());
        return export ? new TelemetryEndpoint(signal, protocol, wireEndpoint, TimeSpan.FromMilliseconds(timeout), headers) : null;
    }

    private static bool IsLoopback(Uri endpoint) =>
        endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || endpoint.Host == "[::1]" ||
        (endpoint.HostNameType == UriHostNameType.IPv4 && endpoint.IsLoopback);

    private static FrozenDictionary<string, object> Resource(Func<string, string?> read)
    {
        const string nameKey = "OTEL_SERVICE_NAME";
        const string resourceKey = "OTEL_RESOURCE_ATTRIBUTES";
        string service = read(nameKey) ?? "scaleset-aws-controller";
        if (!IsIdentity(service, 128))
        {
            throw Invalid(nameKey);
        }

        var overrides = ReadPairs(read(resourceKey), resourceKey);
        string tier = "development";
        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                if (key != "deployment.environment.name" || !IsIdentity(value, 64))
                {
                    throw Invalid(resourceKey);
                }
                tier = value;
            }
        }

        var attributes = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["service.name"] = service,
            ["service.namespace"] = "knightfall.scaleset.aws",
            ["service.version"] = typeof(TelemetrySettings).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
            ["service.instance.id"] = InstanceId,
            ["deployment.environment.name"] = tier,
        };
        return attributes.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static FrozenDictionary<string, string> ReadProfiles(RuntimeConfiguration runtime)
    {
        var profiles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var profile in runtime.Profiles)
        {
            if (TelemetryProfile.From(profile) is { } identity)
            {
                profiles.Add(identity.Id, identity.Provider);
            }
        }
        return profiles.ToFrozenDictionary(StringComparer.Ordinal);
    }

    internal readonly record struct TraceSampling(bool ParentBased, double Ratio);

    private static TraceSampling ReadSampling(Func<string, string?> read)
    {
        const string samplerKey = "OTEL_TRACES_SAMPLER";
        const string ratioKey = "OTEL_TRACES_SAMPLER_ARG";
        string? sampler = read(samplerKey)?.Trim().ToLowerInvariant();
        string? ratio = read(ratioKey);
        if (sampler is "always_on" or "always_off" or "parentbased_always_on" or "parentbased_always_off")
        {
            if (ratio is not null)
            {
                throw Invalid(ratioKey);
            }
            return new TraceSampling(sampler is "parentbased_always_on" or "parentbased_always_off",
                sampler is "always_on" or "parentbased_always_on" ? 1 : 0);
        }
        if (sampler is not (null or "" or "parentbased_traceidratio" or "traceidratio"))
        {
            throw Invalid(samplerKey);
        }
        if (ratio is null)
        {
            return sampler == "traceidratio" ? new TraceSampling(false, 1) : new TraceSampling(true, 0.1);
        }
        if (!double.TryParse(ratio, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double result) ||
            !(result is >= 0 and <= 1))
        {
            throw Invalid(ratioKey);
        }
        return new TraceSampling(sampler != "traceidratio", result);
    }

    private static bool ReadBoolean(string? value, string setting)
    {
        if (value is null)
        {
            return false;
        }
        return bool.TryParse(value, out bool parsed) ? parsed : throw Invalid(setting);
    }

    private static TelemetryProtocol? ReadProtocol(string? value, string setting) => value switch
    {
        null => null,
        "grpc" => TelemetryProtocol.Grpc,
        "http/protobuf" => TelemetryProtocol.HttpProtobuf,
        _ => throw Invalid(setting),
    };

    private static int ReadMilliseconds(string? value, int fallback, int minimum, int maximum, string setting)
    {
        if (value is null)
        {
            return fallback;
        }
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) &&
            parsed >= minimum && parsed <= maximum ? parsed : throw Invalid(setting);
    }

    private static Uri? ReadUri(string? value, string setting)
    {
        if (value is null)
        {
            return null;
        }
        if (value.Length > 2_048 || value.Any(static character => char.IsWhiteSpace(character) || char.IsControl(character) ||
            character is '\ufeff' or '\\' or '?' or '#' or '<' or '>' or '"' or '{' or '}' or '|' or '^' or '`') ||
            (!value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") ||
            endpoint.Host.Length == 0 || endpoint.Port <= 0 || endpoint.UserInfo.Length != 0 ||
            !IsLiteralEndpoint(value))
        {
            throw Invalid(setting);
        }
        return endpoint;
    }

    private static bool IsLiteralEndpoint(string value)
    {
        int locationStart = value.IndexOf("://", StringComparison.Ordinal) + 3;
        var location = value.AsSpan(locationStart);
        int delimiter = location.IndexOf('/');
        var authority = delimiter < 0 ? location : location[..delimiter];
        // Validate the authority independently. System.Uri's whole-IRI check rejects some Unicode paths it can safely encode.
        if (authority.IsEmpty || authority.ContainsAny('@', '%') ||
            !Uri.IsWellFormedUriString(value[..(locationStart + authority.Length)], UriKind.Absolute))
        {
            return false;
        }

        ReadOnlySpan<char> path = delimiter < 0 ? [] : location[delimiter..];
        if (path.ContainsAny('[', ']'))
        {
            return false;
        }
        foreach (var segment in path.Split('/'))
        {
            if (path[segment] is "." or "..")
            {
                return false;
            }
        }
        for (int index = 0; index < path.Length; index++)
        {
            if (char.IsSurrogate(path[index]))
            {
                if (index + 1 >= path.Length || !char.IsSurrogatePair(path[index], path[index + 1]))
                {
                    return false;
                }
                index++;
                continue;
            }
            if (path[index] != '%')
            {
                continue;
            }
            if (index + 2 >= path.Length)
            {
                return false;
            }
            var digits = path.Slice(index + 1, 2);
            if (!byte.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte octet) ||
                char.IsAsciiLetterOrDigit((char)octet) || (octet >= 0x80 && digits.ContainsAnyInRange('a', 'f')) ||
                (char)octet is '.' or '_' or '~' or '-' or '\\' or <= '\u001f' or '\u007f')
            {
                return false;
            }

            index += 2;
        }
        return true;
    }

    private static Uri AppendPath(Uri endpoint, string path) =>
        new(endpoint.AbsoluteUri.TrimEnd('/') + "/" + path, UriKind.Absolute);

    private static FrozenDictionary<string, string>? ReadHeaders(string? value, string setting)
    {
        var headers = ReadPairs(value, setting);
        if (headers is null)
        {
            return null;
        }
        foreach (var (key, headerValue) in headers)
        {
            if (key.Length is 0 or > 64 || key.Any(static character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')) ||
                key.StartsWith("grpc-", StringComparison.OrdinalIgnoreCase) || key.EndsWith("-bin", StringComparison.OrdinalIgnoreCase) ||
                ReservedHeaders.Contains(key) || headerValue.Length > 2_048 || headerValue.Any(static character => character is < ' ' or > '~'))
            {
                throw Invalid(setting);
            }
        }
        return headers.ToFrozenDictionary(static pair => pair.Key.ToLowerInvariant(), static pair => pair.Value, StringComparer.Ordinal);
    }

    private static Dictionary<string, string>? ReadPairs(string? value, string setting)
    {
        if (value is null)
        {
            return null;
        }
        if (value.Length > 8_192)
        {
            throw Invalid(setting);
        }
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (value.Length == 0)
        {
            return pairs;
        }
        foreach (string pair in value.Split(','))
        {
            int delimiter = pair.IndexOf('=');
            if (pairs.Count == 16 || delimiter <= 0 ||
                !pairs.TryAdd(Unescape(pair[..delimiter].Trim(), setting), Unescape(pair[(delimiter + 1)..].Trim(), setting)))
            {
                throw Invalid(setting);
            }
        }
        return pairs;
    }

    private static string Unescape(string value, string setting)
    {
        for (int index = value.IndexOf('%'); index >= 0; index = value.IndexOf('%', index + 3))
        {
            if (index + 2 >= value.Length || !char.IsAsciiHexDigit(value[index + 1]) || !char.IsAsciiHexDigit(value[index + 2]))
            {
                throw Invalid(setting);
            }
        }
        return Uri.UnescapeDataString(value);
    }

    private static bool IsIdentity(string value, int maximum) => value.Length is > 0 && value.Length <= maximum &&
        value.All(static character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');

    private static TelemetrySettingsException Invalid(string setting) => new(setting);

    private sealed record CommonSettings(Uri? Endpoint, TelemetryProtocol Protocol, int Timeout, IReadOnlyDictionary<string, string> Headers);
}

public sealed class TelemetrySettingsException(string setting) : Exception($"Invalid telemetry setting {setting}.")
{
    public string Setting { get; } = setting;
}
