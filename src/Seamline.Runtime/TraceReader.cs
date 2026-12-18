using System.Globalization;
using System.Text.Json;

namespace Seamline.Runtime;

public enum SpanKind
{
    Unspecified,
    Internal,
    Server,
    Client,
    Producer,
    Consumer,
}

public sealed record ObservedSpan(
    string TraceId,
    string SpanId,
    string? ParentSpanId,
    string Service,
    string Name,
    SpanKind Kind,
    long StartNanos,
    long EndNanos,
    IReadOnlyDictionary<string, string> Attributes,
    bool Error)
{
    public double DurationMs => Math.Max(0, EndNanos - StartNanos) / 1_000_000.0;

    public string? Attribute(params string[] keys) => keys.Select(k => Attributes.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));
}

public static class TraceReader
{
    public static IReadOnlyList<ObservedSpan> Read(IEnumerable<string> paths)
    {
        var spans = new List<ObservedSpan>();
        foreach (var path in paths)
        {
            var text = File.ReadAllText(path);
            try
            {
                spans.AddRange(Parse(text));
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{path} is not OTLP JSON: {ex.Message}", ex);
            }
        }

        return [.. spans
            .DistinctBy(s => (s.TraceId, s.SpanId))
            .OrderBy(s => s.TraceId, StringComparer.Ordinal)
            .ThenBy(s => s.StartNanos)
            .ThenBy(s => s.SpanId, StringComparer.Ordinal)];
    }

    public static IEnumerable<ObservedSpan> Parse(string text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0)
        {
            yield break;
        }

        IEnumerable<string> documents = trimmed[0] == '['
            ? [trimmed]
            : IsSingleDocument(trimmed) ? [trimmed] : trimmed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var document in documents)
        {
            using var json = JsonDocument.Parse(document);
            var roots = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray().ToList() : [json.RootElement];
            foreach (var root in roots)
            {
                foreach (var span in FromRequest(root))
                {
                    yield return span;
                }
            }
        }
    }

    private static bool IsSingleDocument(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static IEnumerable<ObservedSpan> FromRequest(JsonElement request)
    {
        if (!Property(request, "resourceSpans", "resource_spans", out var resourceSpans))
        {
            yield break;
        }

        foreach (var resourceSpan in resourceSpans.EnumerateArray())
        {
            var resource = Property(resourceSpan, "resource", "resource", out var r) ? Attributes(r) : new Dictionary<string, string>(StringComparer.Ordinal);
            var service = resource.GetValueOrDefault("service.name") ?? "unknown_service";
            if (!Property(resourceSpan, "scopeSpans", "scope_spans", out var scopes))
            {
                continue;
            }

            foreach (var scope in scopes.EnumerateArray())
            {
                if (!Property(scope, "spans", "spans", out var spans))
                {
                    continue;
                }

                foreach (var span in spans.EnumerateArray())
                {
                    var parent = String(span, "parentSpanId", "parent_span_id");
                    yield return new ObservedSpan(
                        Normalize(String(span, "traceId", "trace_id")),
                        Normalize(String(span, "spanId", "span_id")),
                        string.IsNullOrEmpty(parent) ? null : Normalize(parent),
                        service,
                        String(span, "name", "name") ?? string.Empty,
                        Kind(span),
                        Long(span, "startTimeUnixNano", "start_time_unix_nano"),
                        Long(span, "endTimeUnixNano", "end_time_unix_nano"),
                        Attributes(span),
                        Property(span, "status", "status", out var status) && Code(status) == 2);
                }
            }
        }
    }

    private static Dictionary<string, string> Attributes(JsonElement element)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Property(element, "attributes", "attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var attribute in attributes.EnumerateArray())
        {
            if (String(attribute, "key", "key") is not { } key || !Property(attribute, "value", "value", out var value))
            {
                continue;
            }

            foreach (var property in value.EnumerateObject())
            {
                result[key] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString()!,
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => property.Value.GetRawText(),
                    _ => property.Value.GetRawText(),
                };
                break;
            }
        }

        return result;
    }

    private static SpanKind Kind(JsonElement span)
    {
        if (!Property(span, "kind", "kind", out var kind))
        {
            return SpanKind.Unspecified;
        }

        if (kind.ValueKind == JsonValueKind.Number)
        {
            return kind.TryGetInt32(out var number) && number is >= 0 and <= 5 ? (SpanKind)number : SpanKind.Unspecified;
        }

        return kind.GetString()?.Replace("SPAN_KIND_", string.Empty, StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "INTERNAL" => SpanKind.Internal,
            "SERVER" => SpanKind.Server,
            "CLIENT" => SpanKind.Client,
            "PRODUCER" => SpanKind.Producer,
            "CONSUMER" => SpanKind.Consumer,
            _ => SpanKind.Unspecified,
        };
    }

    private static int Code(JsonElement status)
    {
        if (!Property(status, "code", "code", out var code))
        {
            return 0;
        }

        return code.ValueKind == JsonValueKind.Number ? code.GetInt32() : code.GetString() == "STATUS_CODE_ERROR" ? 2 : 0;
    }

    private static long Long(JsonElement element, string camel, string snake)
    {
        if (!Property(element, camel, snake, out var value))
        {
            return 0;
        }

        return value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    private static string? String(JsonElement element, string camel, string snake) =>
        Property(element, camel, snake, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Property(JsonElement element, string camel, string snake, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && (element.TryGetProperty(camel, out value) || element.TryGetProperty(snake, out value));
    }

    private static string Normalize(string? id) => (id ?? string.Empty).ToLowerInvariant();
}
