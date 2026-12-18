using System.Text;
using System.Text.Json;
using Seamline.Drift;
using Seamline.Findings;
using Seamline.Graph.Model;
using Seamline.Graph.Serialization;
using Seamline.Mcp;
using Spectre.Console;
using static System.FormattableString;

namespace Seamline.Cli;

internal static class DiffCommand
{
    private const int Listed = 15;

    public static async Task<int> RunAsync(string path, string? baseRef, string? headRef, string format, bool failOnDrift, bool noColor)
    {
        DriftReport report;
        try
        {
            var store = new SnapshotStore(SnapshotStore.Locate(path));
            var head = Load(store, headRef);
            var before = baseRef is null ? Previous(store, head) : Load(store, baseRef);
            report = DriftAnalyzer.Compare(State(before), State(head));
        }
        catch (Exception ex) when (ex is SnapshotNotFoundException or IOException or UnauthorizedAccessException or JsonException)
        {
            await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return ExitCodes.UsageError;
        }

        switch (format)
        {
            case "json":
                Console.WriteLine(JsonSerializer.Serialize(report, SeamlineJson.Options));
                break;
            case "markdown":
                Console.Write(Markdown(report));
                break;
            default:
                Text(ConsoleReport.Create(Console.Out, noColor, Console.IsOutputRedirected), report);
                break;
        }

        return failOnDrift && report.Summary.HasStructuralDrift ? ExitCodes.GateFailed : ExitCodes.Success;
    }

    public static SnapshotState State(Snapshot snapshot) =>
        new(snapshot.Manifest.SnapshotId, snapshot.Manifest.Input, snapshot.Manifest.CreatedAt, snapshot.Graph, snapshot.Findings.Findings, snapshot.Coverage);

    public static int History(string path, bool json, bool noColor)
    {
        SnapshotStore store;
        IReadOnlyList<SnapshotManifest> manifests;
        try
        {
            store = new SnapshotStore(SnapshotStore.Locate(path));
            manifests = store.List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine(ex.Message);
            return ExitCodes.UsageError;
        }

        var rows = manifests.Reverse().Select(m =>
        {
            var s = store.Load(m.SnapshotId);
            var findings = s.Findings.Findings;
            return new
            {
                m.SnapshotId,
                m.CreatedAt,
                m.Mode,
                Projects = s.Coverage.Projects.Loaded,
                Types = s.Graph.Nodes.Count(n => n.Kind is NodeKind.Class or NodeKind.Interface),
                Edges = s.Graph.Edges.Count,
                ResolvedRatio = Math.Round(s.Coverage.References.ResolvedRatio, 4),
                Cycles = findings.Count(f => f.RuleId.StartsWith("SL-CYCLE", StringComparison.Ordinal)),
                Major = findings.Count(f => f.Severity >= Severity.Major),
                Findings = findings.Count,
            };
        }).ToList();

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(rows, SeamlineJson.Options));
            return ExitCodes.Success;
        }

        var console = ConsoleReport.Create(Console.Out, noColor, Console.IsOutputRedirected);
        var table = new Table().Border(TableBorder.Simple).BorderColor(Color.Grey)
            .AddColumn("Snapshot").AddColumn("Created").AddColumn("Mode")
            .AddColumn(new TableColumn("Projects").RightAligned()).AddColumn(new TableColumn("Types").RightAligned())
            .AddColumn(new TableColumn("Edges").RightAligned()).AddColumn(new TableColumn("Resolved").RightAligned())
            .AddColumn(new TableColumn("Cycles").RightAligned()).AddColumn(new TableColumn("Major+").RightAligned())
            .AddColumn(new TableColumn("Findings").RightAligned());
        foreach (var r in rows)
        {
            table.AddRow(
                r.SnapshotId, r.CreatedAt.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), r.Mode,
                Invariant($"{r.Projects}"), Invariant($"{r.Types}"), Invariant($"{r.Edges}"), Invariant($"{r.ResolvedRatio * 100:0.0}%"),
                Invariant($"{r.Cycles}"), Invariant($"{r.Major}"), Invariant($"{r.Findings}"));
        }

        console.Write(table);
        if (rows.Count > 1)
        {
            console.MarkupLine("[grey]Compare any two with: seamline diff --base <id> --head <id>[/]");
        }

        return ExitCodes.Success;
    }

    public static Snapshot Load(SnapshotStore store, string? reference)
    {
        if (reference is not null && Directory.Exists(reference))
        {
            var full = Path.GetFullPath(reference);
            return File.Exists(Path.Combine(full, "manifest.json"))
                ? new SnapshotStore(Path.GetDirectoryName(Path.GetDirectoryName(full))!).Load(Path.GetFileName(full))
                : new SnapshotStore(SnapshotStore.Locate(full)).Load();
        }

        return store.Load(reference);
    }

    public static Snapshot Previous(SnapshotStore store, Snapshot head)
    {
        var previous = store.List().FirstOrDefault(m => m.SnapshotId != head.Manifest.SnapshotId && m.CreatedAt <= head.Manifest.CreatedAt)
            ?? throw new SnapshotNotFoundException($"Only one snapshot in {store.Root}. Analyze again after a change, or pass --base with another snapshot id or folder.");
        return store.Load(previous.SnapshotId);
    }

    public static string Headline(DriftSummary s)
    {
        var parts = new List<string>();
        void Add(int added, int removed, string what)
        {
            if (added + removed > 0)
            {
                parts.Add(Invariant($"{what} +{added} −{removed}"));
            }
        }

        Add(s.ProjectDependenciesAdded, s.ProjectDependenciesRemoved, "project dependencies");
        Add(s.NamespaceDependenciesAdded, s.NamespaceDependenciesRemoved, "namespace dependencies");
        Add(s.CyclesAdded, s.CyclesResolved, "cycles");
        Add(s.FindingsAdded, s.FindingsResolved, "findings");
        Add(s.ElementsAdded, s.ElementsRemoved, "elements");
        if (s.TableAccessAdded > 0)
        {
            parts.Add(Invariant($"new table access {s.TableAccessAdded}"));
        }

        return parts.Count == 0 ? "No architectural drift." : string.Join(" · ", parts);
    }

    private static void Text(IAnsiConsole console, DriftReport report)
    {
        console.WriteLine();
        console.MarkupLine(Invariant($"[bold]Drift[/] {Markup.Escape(report.Base.SnapshotId)} [grey]→[/] {Markup.Escape(report.Head.SnapshotId)}"));
        console.MarkupLine(Markup.Escape(Headline(report.Summary)));
        Section(console, "New dependencies", report.AddedDependencies.Select(d => Invariant($"[green]+[/] {Markup.Escape(d.Source)} → {Markup.Escape(d.Target)} [grey]({d.Level}, {d.Weight})[/]")).ToList());
        Section(console, "Removed dependencies", report.RemovedDependencies.Select(d => Invariant($"[red]−[/] {Markup.Escape(d.Source)} → {Markup.Escape(d.Target)} [grey]({d.Level})[/]")).ToList());
        Section(console, "New table access", report.AddedTableAccess.Select(t => $"[green]+[/] {Markup.Escape(t.Project)} {t.Access} {Markup.Escape(t.Table)}").ToList());
        Section(console, "New findings", report.NewFindings.Select(f => $"{ConsoleReport.Badge(f.Severity)} [bold]{Markup.Escape(f.RuleId)}[/] {Markup.Escape(f.Message)}").ToList());
        Section(console, "Resolved findings", report.ResolvedFindings.Select(f => $"[green]✔[/] [bold]{Markup.Escape(f.RuleId)}[/] {Markup.Escape(f.Message)}").ToList());
        Section(console, "Coupling changes", report.MetricChanges.Select(m => Invariant($"{Markup.Escape(m.Project)} [grey]Ca[/] {m.AfferentBefore}→{m.AfferentAfter} [grey]Ce[/] {m.EfferentBefore}→{m.EfferentAfter} [grey]I[/] {m.InstabilityBefore:0.00}→{m.InstabilityAfter:0.00}")).ToList());
        Section(console, "Added elements", report.AddedElements.Select(e => $"[green]+[/] {WireName.Of(e.Kind)} {Markup.Escape(e.Name)}").ToList());
        Section(console, "Removed elements", report.RemovedElements.Select(e => $"[red]−[/] {WireName.Of(e.Kind)} {Markup.Escape(e.Name)}").ToList());
        foreach (var note in report.Notes)
        {
            console.MarkupLine($"[yellow]![/] [grey]{Markup.Escape(note)}[/]");
        }
    }

    private static void Section(IAnsiConsole console, string title, List<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        console.WriteLine();
        console.MarkupLine(Invariant($"[bold]{title}[/] [grey]{lines.Count}[/]"));
        foreach (var line in lines.Take(Listed))
        {
            console.MarkupLine("  " + line);
        }

        if (lines.Count > Listed)
        {
            console.MarkupLine(Invariant($"  [grey]… {lines.Count - Listed} more with --format json[/]"));
        }
    }

    public static string Markdown(DriftReport report)
    {
        var text = new StringBuilder();
        text.AppendLine("### Architecture drift").AppendLine();
        text.AppendLine(Invariant($"`{report.Base.SnapshotId}` → `{report.Head.SnapshotId}`: {Headline(report.Summary)}")).AppendLine();

        void Table(string title, string header, IEnumerable<string> rows)
        {
            var list = rows.ToList();
            if (list.Count == 0)
            {
                return;
            }

            text.AppendLine(Invariant($"**{title}** ({list.Count})")).AppendLine();
            text.AppendLine(header).AppendLine(string.Concat(header.Split('|').Skip(1).SkipLast(1).Select(_ => "|---")) + "|");
            foreach (var row in list.Take(50))
            {
                text.AppendLine(row);
            }

            text.AppendLine();
        }

        Table("New dependencies", "| Level | From | To | Sites |", report.AddedDependencies.Select(d => Invariant($"| {d.Level} | {Cell(d.Source)} | {Cell(d.Target)} | {d.Weight} |")));
        Table("Removed dependencies", "| Level | From | To |", report.RemovedDependencies.Select(d => $"| {d.Level} | {Cell(d.Source)} | {Cell(d.Target)} |"));
        Table("New table access", "| Project | Access | Table |", report.AddedTableAccess.Select(t => $"| {Cell(t.Project)} | {t.Access} | {Cell(t.Table)} |"));
        Table("New findings", "| Severity | Rule | Finding |", report.NewFindings.Select(f => $"| {WireName.Of(f.Severity)} | {f.RuleId} | {Cell(f.Message)} |"));
        Table("Resolved findings", "| Severity | Rule | Finding |", report.ResolvedFindings.Select(f => $"| {WireName.Of(f.Severity)} | {f.RuleId} | {Cell(f.Message)} |"));
        Table("Coupling changes", "| Project | Ca | Ce | Instability |", report.MetricChanges.Select(m => Invariant($"| {Cell(m.Project)} | {m.AfferentBefore} → {m.AfferentAfter} | {m.EfferentBefore} → {m.EfferentAfter} | {m.InstabilityBefore:0.00} → {m.InstabilityAfter:0.00} |")));
        foreach (var note in report.Notes)
        {
            text.AppendLine(Invariant($"> {note}")).AppendLine();
        }

        return text.ToString();
    }

    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal);
}
