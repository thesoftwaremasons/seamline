using Seamline.Runtime;

namespace Seamline.UnitTests;

public class TraceReaderTests
{
    private const string Otlp = """
        {"resourceSpans":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"shop-web"}}]},
          "scopeSpans":[{"spans":[
            {"traceId":"AB01","spanId":"01","name":"GET /","kind":2,"startTimeUnixNano":"1000000","endTimeUnixNano":"5000000",
             "attributes":[{"key":"http.route","value":{"stringValue":"/"}},{"key":"http.response.status_code","value":{"intValue":"500"}}],
             "status":{"code":2}},
            {"traceId":"AB01","spanId":"02","parentSpanId":"01","name":"SELECT","kind":"SPAN_KIND_CLIENT","startTimeUnixNano":2000000,"endTimeUnixNano":3000000}
          ]}]}]}
        """;

    [Fact]
    public void Reads_an_otlp_export()
    {
        var spans = TraceReader.Parse(Otlp).ToList();

        Assert.Equal(2, spans.Count);
        var server = spans[0];
        Assert.Equal(("ab01", "01", (string?)null), (server.TraceId, server.SpanId, server.ParentSpanId));
        Assert.Equal("shop-web", server.Service);
        Assert.Equal(SpanKind.Server, server.Kind);
        Assert.Equal(4, server.DurationMs);
        Assert.Equal("500", server.Attribute("http.status_code", "http.response.status_code"));
        Assert.True(server.Error);

        Assert.Equal(SpanKind.Client, spans[1].Kind);
        Assert.Equal("01", spans[1].ParentSpanId);
        Assert.False(spans[1].Error);
    }

    [Fact]
    public void Reads_json_lines_with_snake_case_keys()
    {
        const string line = """{"resource_spans":[{"resource":{"attributes":[{"key":"service.name","value":{"string_value":"api"}}]},"scope_spans":[{"spans":[{"trace_id":"T","span_id":"S","name":"work","kind":"SPAN_KIND_INTERNAL","start_time_unix_nano":"0","end_time_unix_nano":"1000000","status":{"code":"STATUS_CODE_ERROR"}}]}]}]}""";

        var spans = TraceReader.Parse(line + "\n" + line.Replace("\"S\"", "\"S2\"", StringComparison.Ordinal)).ToList();

        Assert.Equal(["s", "s2"], spans.Select(s => s.SpanId));
        Assert.All(spans, s => Assert.Equal(("api", SpanKind.Internal, true), (s.Service, s.Kind, s.Error)));
    }

    [Fact]
    public void Reads_an_array_of_exports()
    {
        var spans = TraceReader.Parse("[" + Otlp + "," + Otlp.Replace("AB01", "CD02", StringComparison.Ordinal) + "]").ToList();

        Assert.Equal(["ab01", "cd02"], spans.Select(s => s.TraceId).Distinct());
    }

    [Fact]
    public void Rejects_a_file_that_is_not_json()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not json");
            Assert.Throws<InvalidDataException>(() => TraceReader.Read([path]));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
