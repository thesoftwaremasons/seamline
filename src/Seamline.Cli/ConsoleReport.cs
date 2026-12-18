using Seamline.Analysis.DotNet;
using Seamline.Discovery;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Migration;
using Seamline.Runtime;
using Spectre.Console;
using Spectre.Console.Rendering;
using static System.FormattableString;

namespace Seamline.Cli;

internal static class ConsoleReport
{
    private const int FindingsPerRule = 5;
    private const int BoundariesShown = 8;

    public static readonly IReadOnlyDictionary<string, string> RuleNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SL-CYCLE-001"] = "Namespace dependency cycle",
        ["SL-CYCLE-002"] = "Type dependency cycle",
        ["SL-CYCLE-003"] = "Project dependency cycle",
        ["SL-COV-001"] = "Project failed to load",
        ["SL-COV-002"] = "Unresolved references",
        ["SL-DYN-001"] = "Call through reflection or dynamic",
        ["SL-DATA-001"] = "Database query inside a loop",
        ["SL-GOV-001"] = "Policy exemption expired",
        ["SL-GOV-002"] = "Policy exemption matches nothing",
        ["SL-RUN-001"] = "Runtime call missing from the static graph",
        ["SL-RUN-002"] = "Runtime dependency between services",
        ["SL-RUN-003"] = "Table access invisible to static analysis",
        ["SL-RUN-004"] = "Long synchronous call chain",
    };

    public static IAnsiConsole Create(TextWriter writer, bool noColor, bool redirected)
    {
        var plain = noColor || redirected;
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = plain ? AnsiSupport.No : AnsiSupport.Detect,
            ColorSystem = plain ? ColorSystemSupport.NoColors : ColorSystemSupport.Detect,
            Interactive = redirected ? InteractionSupport.No : InteractionSupport.Detect,
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = !plain },
            Out = new AnsiConsoleOutput(writer),
        });
        if (plain)
        {
            console.Profile.Capabilities.Ansi = false;
            console.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
        }

        if (redirected)
        {
            console.Profile.Width = 120;
        }

        return console;
    }

    public static void Summary(IAnsiConsole console, string input, AnalysisResult result, FindingsDocument findings)
    {
        var coverage = result.Coverage;
        var references = coverage.References;
        var failed = coverage.Projects.Failed.Count;

        console.WriteLine();
        console.MarkupLine(Invariant($"[bold]Seamline[/] [grey]·[/] {Markup.Escape(input)} [grey]·[/] {(result.Mode == AnalysisMode.Safe ? "[yellow]safe mode[/]" : "[green]trusted mode[/]")}"));

        var grid = new Grid().AddColumn(new GridColumn().NoWrap().PadRight(3)).AddColumn();
        grid.AddRow(new Markup("[grey]Projects[/]"), new Markup(Invariant($"[bold]{coverage.Projects.Loaded}[/] loaded{(failed > 0 ? $" · [red bold]{failed} failed[/]" : " · 0 failed")}")));
        grid.AddRow(new Markup("[grey]References[/]"), new Markup(Invariant($"{Meter(references.ResolvedRatio)} [bold]{references.ResolvedRatio * 100:0.0}%[/] resolved [grey]({references.Resolved:N0} of {references.Total:N0})[/]")));
        grid.AddRow(new Markup("[grey]Graph[/]"), new Markup(Invariant($"[bold]{result.Graph.Nodes.Count:N0}[/] nodes · [bold]{result.Graph.Edges.Count:N0}[/] edges")));
        grid.AddRow(new Markup("[grey]Findings[/]"), new Markup(Counts(findings.Findings)));
        console.Write(new Panel(grid).Border(BoxBorder.Rounded).BorderColor(Color.Grey).Padding(1, 0, 1, 0));

        if (result.Mode == AnalysisMode.Safe)
        {
            console.MarkupLine("[yellow]![/] [grey]Safe mode: MSBuild was not evaluated and no repository code ran. Re-run with[/] --trust [grey]for full analysis.[/]");
        }
    }

    public static void Findings(IAnsiConsole console, FindingsDocument findings, string directory)
    {
        console.WriteLine();
        if (findings.Findings.Count == 0)
        {
            console.MarkupLine("[green]No findings.[/]");
        }

        foreach (var group in findings.Findings.GroupBy(f => f.RuleId).OrderByDescending(g => g.Max(f => f.Severity)).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var list = group.ToList();
            var titles = list.Select(Title).Distinct(StringComparer.Ordinal).ToList();
            var heading = titles.Count == 1 ? titles[0] : RuleNames.GetValueOrDefault(group.Key, group.Key);
            console.MarkupLine(Invariant($"{Badge(list.Max(f => f.Severity))} [bold]{group.Key}[/] {Markup.Escape(heading)} [grey]×{list.Count}[/]"));
            foreach (var finding in list.Take(FindingsPerRule))
            {
                var text = titles.Count == 1 ? finding.Message : $"{finding.Title}: {finding.Message}";
                console.Write(new Padder(new Markup(Invariant($"[grey]•[/] {Markup.Escape(text)} [grey]({WireName.Of(finding.Confidence)})[/]")), new Padding(3, 0, 0, 0)));
            }

            if (list.Count > FindingsPerRule)
            {
                console.MarkupLine(Invariant($"   [grey]… {list.Count - FindingsPerRule} more in findings.json[/]"));
            }

            console.WriteLine();
        }

        console.MarkupLine(Invariant($"[grey]Snapshot:[/] {Markup.Escape(directory)}"));
    }

    public static void Extraction(IAnsiConsole console, ExtractionReport report)
    {
        var s = report.Summary;
        var d = report.Distributed;
        var a = d.Assumptions;

        var numbers = new Grid()
            .AddColumn(new GridColumn().NoWrap().PadRight(2))
            .AddColumn(new GridColumn().PadRight(4))
            .AddColumn(new GridColumn().NoWrap().PadRight(2))
            .AddColumn();
        numbers.AddRow(
            new Markup("[grey]Module[/]"), new Markup(Invariant($"{s.ModuleTypes} types, {s.ModuleMethods} methods")),
            new Markup("[grey]Calls in / out[/]"), new Markup(Invariant($"[bold]{s.InboundCallEdges}[/] / [bold]{s.OutboundCallEdges}[/]")));
        numbers.AddRow(
            new Markup("[grey]N+1 risks[/]"), Number(s.CallsInLoops),
            new Markup("[grey]Split transactions[/]"), Number(s.SplitTransactions));
        numbers.AddRow(
            new Markup("[grey]Shared tables[/]"), Number(s.SharedTables),
            new Markup("[grey]Contract types[/]"), new Markup(Invariant($"[bold]{s.ContractTypes}[/]")));
        numbers.AddRow(
            new Markup("[grey]If it is down[/]"), new Markup(Invariant($"{Highlight($"{d.BlastRadius.FailingEntryPoints} of {d.BlastRadius.EntryPoints}", d.BlastRadius.FailingEntryPoints > 0)} entry points fail ({d.BlastRadius.Share * 100:0}%)")),
            new Markup("[grey]Worst added latency[/]"), new Markup(Invariant($"{Highlight($"{s.WorstAddedLatencyMs:0.#} ms", s.WorstAddedLatencyMs > a.LatencyBudgetMs)} [grey]budget {a.LatencyBudgetMs:0.#} ms[/]")));
        numbers.AddRow(
            new Markup("[grey]Worst path[/]"), new Markup(Invariant($"{Highlight($"{s.WorstAvailability * 100:0.###}%", s.WorstAvailability < a.AvailabilityTarget)} available [grey]target {a.AvailabilityTarget * 100:0.###}%[/]")),
            new Text(string.Empty), new Text(string.Empty));

        var tree = new Tree(new Markup(report.Findings.Count == 0 ? "[green]Nothing blocks this extraction.[/]" : Invariant($"[bold]Findings[/] {Counts(report.Findings)}"))).Guide(TreeGuide.Line);
        foreach (var finding in report.Findings)
        {
            var node = tree.AddNode(new Markup(Invariant($"{Badge(finding.Severity)} [bold]{finding.RuleId}[/] {Markup.Escape(finding.Message)}")));
            if (finding.Remediation is not null)
            {
                node.AddNode(new Markup(Invariant($"[grey]→ {Markup.Escape(finding.Remediation)}[/]")));
            }
        }

        var readiness = report.Plan?.Readiness is { } r
            ? new Markup(Invariant($"Readiness {Score(r)} · {report.Plan!.Steps.Count} step plan: [grey]seamline plan --module {Markup.Escape(report.Module)}[/]"))
            : new Markup(string.Empty);

        var assumptions = new Markup(Invariant($"[grey]Model, not measurement: {a.RoundTripMs:0.##} ms per round trip (p99 {a.RoundTripP99Ms:0.##} ms), loops run {a.LoopIterations}×, {a.ServiceAvailability * 100:0.###}% service availability, {a.CallFailureRate * 100:0.###}% call failures. Change with --assume.[/]"));

        console.WriteLine();
        console.Write(new Panel(new Rows(numbers, new Text(string.Empty), tree, new Text(string.Empty), readiness, assumptions))
            .Header(Invariant($" Extraction impact: [bold]{Markup.Escape(report.Module)}[/] "))
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Grey)
            .Padding(1, 0, 1, 0));
    }

    public static void Boundaries(IAnsiConsole console, BoundaryReport report)
    {
        if (report.Candidates.Count == 0)
        {
            return;
        }

        var table = new Table().Border(TableBorder.Simple).BorderColor(Color.Grey)
            .AddColumn("Candidate")
            .AddColumn(new TableColumn("Types").RightAligned())
            .AddColumn(new TableColumn("Cohesion").RightAligned())
            .AddColumn("Core types")
            .AddColumn("Shared tables")
            .AddColumn("Confidence");
        foreach (var candidate in report.Candidates.Take(BoundariesShown))
        {
            table.AddRow(
                new Markup(Invariant($"[bold]{Markup.Escape(candidate.Name)}[/]")),
                new Text(Invariant($"{candidate.Types}")),
                new Markup(Invariant($"{Highlight($"{candidate.Cohesion * 100:0}%", candidate.Cohesion < 0.5)}")),
                new Text(string.Join(", ", candidate.Core)),
                new Markup(candidate.SharedTables.Count == 0 ? "[grey]none[/]" : Invariant($"[darkorange]{Markup.Escape(string.Join(", ", candidate.SharedTables))}[/]")),
                new Text(WireName.Of(candidate.Confidence)));
        }

        var history = report.Inputs.HistoryUsed
            ? Invariant($"{report.Inputs.HistoryCommits:N0} commits of git history")
            : "no git history (add --history)";
        var notes = new List<IRenderable>
        {
            table,
            new Markup(Invariant($"[grey]Modularity {report.Modularity:0.00} from code dependencies, shared tables and {history}.{(report.Candidates.Count > BoundariesShown ? $" {report.Candidates.Count - BoundariesShown} more in boundaries.json." : string.Empty)}[/]")),
        };
        foreach (var split in report.NamespaceSplits.Take(3))
        {
            notes.Add(new Markup(Invariant($"[grey]•[/] {Markup.Escape(split.Namespace)} [grey]is split across[/] {Markup.Escape(string.Join(", ", split.Candidates.Select(c => $"{c.Candidate} ({c.Types})")))}")));
        }

        notes.Add(new Markup(Invariant($"[grey]{Markup.Escape(report.Caveat)}[/]")));

        console.WriteLine();
        console.Write(new Panel(new Rows(notes))
            .Header(" Candidate boundaries ")
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Grey)
            .Padding(1, 0, 1, 0));
    }

    public static void Ranking(IAnsiConsole console, IReadOnlyList<RankedExtraction> ranking)
    {
        var table = new Table().Border(TableBorder.Simple).BorderColor(Color.Grey)
            .AddColumn(new TableColumn("#").RightAligned())
            .AddColumn("Module")
            .AddColumn(new TableColumn("Readiness").RightAligned())
            .AddColumn("Band")
            .AddColumn(new TableColumn("Blockers").RightAligned())
            .AddColumn(new TableColumn("Steps").RightAligned());
        foreach (var r in ranking)
        {
            table.AddRow(
                new Text(Invariant($"{r.Rank}")),
                new Markup(Invariant($"[bold]{Markup.Escape(r.Module)}[/]")),
                new Text(Invariant($"{r.Score}/100")),
                new Markup(BandMarkup(r.Band)),
                Number(r.Blockers.Count),
                new Text(Invariant($"{r.Steps}")));
        }

        console.WriteLine();
        console.Write(new Panel(new Rows(table, new Markup("[grey]Ordered by blockers, then readiness. Show one plan with --module, or all with --format markdown.[/]")))
            .Header(" Proposed extraction order ")
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Grey)
            .Padding(1, 0, 1, 0));
    }

    public static void Plan(IAnsiConsole console, MigrationPlan plan)
    {
        var r = plan.Readiness;
        var factors = new Table().Border(TableBorder.Simple).BorderColor(Color.Grey)
            .AddColumn("Factor")
            .AddColumn(new TableColumn("Score").RightAligned())
            .AddColumn(new TableColumn("Weight").RightAligned())
            .AddColumn("Evidence");
        foreach (var f in r.Factors)
        {
            factors.AddRow(
                new Text(f.Name),
                new Markup(f.Score is { } score ? Highlight(Invariant($"{score * 100:0}%"), score < 0.5) : "[grey]not scored[/]"),
                new Text(Invariant($"{f.Weight:0.#}")),
                new Text(f.Detail));
        }

        var steps = new Tree(new Markup("[bold]Steps[/]")).Guide(TreeGuide.Line);
        foreach (var phase in plan.Steps.GroupBy(s => s.Phase))
        {
            var node = steps.AddNode(new Markup(Invariant($"[bold]{Markup.Escape(phase.Key)}[/]")));
            foreach (var step in phase)
            {
                var item = node.AddNode(new Markup(Invariant($"{step.Order}. {Markup.Escape(step.Title)} [grey]({Markup.Escape(step.Pattern)}, effort {step.Effort})[/]")));
                foreach (var task in step.Tasks)
                {
                    item.AddNode(new Markup(Invariant($"[grey]{Markup.Escape(task)}[/]")));
                }
            }
        }

        var rows = new List<IRenderable> { new Markup(Invariant($"Readiness {Score(r)}")), factors };
        if (r.Blockers.Count > 0)
        {
            rows.Add(new Markup(Invariant($"[bold red]Blockers[/] {Markup.Escape(string.Join("; ", r.Blockers))}")));
        }

        rows.Add(new Text(string.Empty));
        rows.Add(steps);
        rows.Add(new Text(string.Empty));
        rows.Add(new Markup(Invariant($"[grey]{Markup.Escape(plan.Caveat)}[/]")));

        console.WriteLine();
        console.Write(new Panel(new Rows(rows))
            .Header(Invariant($" Migration plan: [bold]{Markup.Escape(plan.Module)}[/] "))
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Grey)
            .Padding(1, 0, 1, 0));
    }

    private static string Score(ReadinessAssessment r) =>
        Invariant($"[bold]{r.Score}/100[/] {BandMarkup(r.Band)}");

    private static string BandMarkup(string band) => band switch
    {
        "ready" => "[green]ready[/]",
        "needs_preparation" => "[yellow]needs preparation[/]",
        _ => "[red]not ready[/]",
    };

    public static void Runtime(IAnsiConsole console, RuntimeReport report)
    {
        var i = report.Inputs;
        var grid = new Grid().AddColumn(new GridColumn().NoWrap().PadRight(3)).AddColumn();
        grid.AddRow(new Markup("[grey]Traces[/]"), new Markup(Invariant($"[bold]{i.Traces}[/] traces · [bold]{i.Spans}[/] spans · [bold]{i.Services}[/] services · [bold]{i.SpansMappedToCode}[/] spans mapped to code")));
        grid.AddRow(new Markup("[grey]Method calls[/]"), new Markup(Invariant($"[bold]{report.MethodCallsConfirmed}[/] of {report.MethodCallsObserved} observed calls confirmed by the static graph")));
        if (report.Calibration is { } c)
        {
            grid.AddRow(new Markup("[grey]Round trip[/]"), new Markup(Invariant($"p50 [bold]{c.RoundTripP50Ms:0.##} ms[/] · p99 [bold]{c.RoundTripP99Ms:0.##} ms[/] [grey]from {c.Samples} cross-service calls[/]")));
        }

        var calls = new Table().Border(TableBorder.Simple).BorderColor(Color.Grey)
            .AddColumn("Caller").AddColumn("Callee").AddColumn(new TableColumn("Calls").RightAligned()).AddColumn(new TableColumn("p50").RightAligned()).AddColumn(new TableColumn("p99").RightAligned()).AddColumn("In static graph");
        foreach (var call in report.ServiceCalls)
        {
            calls.AddRow(
                Markup.Escape(call.From),
                Markup.Escape(call.To),
                Invariant($"{call.Calls}{(call.Errors > 0 ? $" [red]({call.Errors} failed)[/]" : string.Empty)}"),
                Invariant($"{call.P50Ms:0.#} ms"),
                Invariant($"{call.P99Ms:0.#} ms"),
                call.StaticDependency ? "[green]yes[/]" : "[darkorange]no[/]");
        }

        var tree = new Tree(new Markup(report.Findings.Count == 0 ? "[green]The traces agree with the static graph.[/]" : Invariant($"[bold]Findings[/] {Counts(report.Findings)}"))).Guide(TreeGuide.Line);
        foreach (var finding in report.Findings)
        {
            var node = tree.AddNode(new Markup(Invariant($"{Badge(finding.Severity)} [bold]{finding.RuleId}[/] {Markup.Escape(finding.Message)}")));
            if (finding.Remediation is not null)
            {
                node.AddNode(new Markup(Invariant($"[grey]→ {Markup.Escape(finding.Remediation)}[/]")));
            }
        }

        IRenderable[] rows = report.Calibration is { Assume.Count: > 0 } calibration
            ? [grid, calls, tree, new Text(string.Empty), new Markup(Markup.Escape($"Use measured latency in extraction models: {string.Join(' ', calibration.Assume.Select(a => $"--assume {a}"))}"), new Style(Color.Grey))]
            : [grid, calls, tree];

        console.WriteLine();
        console.Write(new Panel(new Rows(rows))
            .Header(" Runtime evidence ")
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Grey)
            .Padding(1, 0, 1, 0));
    }

    public static string Badge(Severity severity) => severity switch
    {
        Severity.Critical => "[bold white on red] ✖ CRITICAL [/]",
        Severity.Major => "[bold black on darkorange] ▲ MAJOR [/]",
        Severity.Minor => "[black on yellow] ● MINOR [/]",
        _ => "[white on blue] i INFO [/]",
    };

    private static string Counts(IReadOnlyCollection<Finding> findings)
    {
        if (findings.Count == 0)
        {
            return "[green]none[/]";
        }

        var parts = Enum.GetValues<Severity>()
            .Reverse()
            .Select(severity => (Severity: severity, Count: findings.Count(f => f.Severity == severity)))
            .Where(x => x.Count > 0)
            .Select(x => Invariant($"[{SeverityStyle(x.Severity)}]{x.Count} {WireName.Of(x.Severity)}[/]"));
        return string.Join(" [grey]·[/] ", parts);
    }

    private static string SeverityStyle(Severity severity) => severity switch
    {
        Severity.Critical => "red bold",
        Severity.Major => "darkorange bold",
        Severity.Minor => "yellow",
        _ => "blue",
    };

    private static string Title(Finding finding)
    {
        var parenthesis = finding.Title.IndexOf(" (", StringComparison.Ordinal);
        return parenthesis > 0 ? finding.Title[..parenthesis] : finding.Title;
    }

    private static string Meter(double ratio)
    {
        const int width = 20;
        var filled = (int)Math.Round(Math.Clamp(ratio, 0, 1) * width);
        var color = ratio >= 0.9 ? "green" : ratio >= 0.7 ? "yellow" : "red";
        return $"[{color}]{new string('━', filled)}[/][grey]{new string('─', width - filled)}[/]";
    }

    private static Markup Number(int value) => new(value > 0 ? Invariant($"[bold darkorange]{value}[/]") : "[bold]0[/]");

    private static string Highlight(string text, bool bad) => bad ? $"[bold red]{Markup.Escape(text)}[/]" : $"[bold]{Markup.Escape(text)}[/]";
}
