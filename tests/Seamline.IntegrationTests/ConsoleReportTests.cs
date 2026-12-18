using Seamline.Analysis.DotNet;
using Seamline.Cli;
using Seamline.Migration;

namespace Seamline.IntegrationTests;

public class ConsoleReportTests
{
    [Fact]
    public async Task Plain_output_has_no_escape_codes_and_labels_every_severity()
    {
        var (result, findings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);
        var report = ExtractionImpactAnalyzer.Analyze(result.Graph, ModuleBoundary.Resolve(result.Graph, "Shop.Inventory")!, result.Snapshot.Id);
        using var writer = new StringWriter();
        var console = ConsoleReport.Create(writer, noColor: true, redirected: true);

        ConsoleReport.Summary(console, "SampleApplication.slnx", result, findings);
        ConsoleReport.Findings(console, findings, "snapshot");
        ConsoleReport.Extraction(console, report);
        ConsoleReport.Plan(console, report.Plan!);

        var text = writer.ToString();
        Assert.DoesNotContain('\u001b', text);
        Assert.Contains("SampleApplication.slnx · safe mode", text, StringComparison.Ordinal);
        Assert.Contains("▲ MAJOR", text, StringComparison.Ordinal);
        Assert.Contains("✖ CRITICAL", text, StringComparison.Ordinal);
        Assert.Contains("SL-CYCLE-001 Namespace dependency cycle ×2", text, StringComparison.Ordinal);
        Assert.Contains("Extraction impact: Shop.Inventory", text, StringComparison.Ordinal);
        Assert.Contains("4 of 12 entry points fail", text, StringComparison.Ordinal);
        Assert.Contains("seamline plan --module Shop.Inventory", text, StringComparison.Ordinal);
        Assert.Contains("Migration plan: Shop.Inventory", text, StringComparison.Ordinal);
        Assert.Contains("Strangler Fig", text, StringComparison.Ordinal);
        Assert.All(text.Split('\n'), line => Assert.True(line.TrimEnd().Length <= 120, line));
    }
}
