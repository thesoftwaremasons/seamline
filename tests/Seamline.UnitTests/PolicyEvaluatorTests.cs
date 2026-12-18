using Seamline.Findings;
using Seamline.Governance;
using Seamline.Graph.Model;

namespace Seamline.UnitTests;

public class PolicyEvaluatorTests
{
    private static readonly DateOnly Today = new(2026, 12, 18);

    [Fact]
    public void Deny_rules_report_one_finding_per_type_pair()
    {
        var graph = Layers();

        var result = Evaluate(graph, """
            version: 1
            rules:
              - id: ARCH001
                name: Domain isolation
                source: { namespace: "App.Domain" }
                target: { namespace: "App.Infrastructure" }
            """);

        var finding = Assert.Single(result.Findings);
        Assert.Equal(("ARCH001", Severity.Major, "governance"), (finding.RuleId, finding.Severity, finding.Category));
        Assert.Equal("Order depends on SqlStore (references, 2 sites), which Domain isolation forbids", finding.Message);
        Assert.Equal(2, finding.Evidence.Count);
    }

    [Fact]
    public void Only_rules_allow_the_listed_targets_and_the_source_itself()
    {
        var graph = Layers();

        var result = Evaluate(graph, """
            version: 1
            rules:
              - id: ARCH002
                name: Web uses the domain only
                action: only
                source: { namespace: "App.Web" }
                target: { namespace: "App.Domain" }
            """);

        var finding = Assert.Single(result.Findings);
        Assert.Contains("Controller depends on SqlStore", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Excluded_sources_and_type_names_match_simple_or_full_names()
    {
        var graph = Layers();

        var result = Evaluate(graph, """
            version: 1
            rules:
              - id: ARCH003
                source: { namespace: "App.*", exclude: { type: "App.Domain.Order" } }
                target: { type: SqlStore }
            """);

        Assert.Contains("Controller depends on SqlStore", Assert.Single(result.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Table_and_package_selectors_match_only_tables_and_packages()
    {
        var graph = Layers();
        var store = graph.FindByKey(NodeKind.Class, "App|T:App.Infrastructure.SqlStore")!;
        var order = graph.FindByKey(NodeKind.Class, "App|T:App.Domain.Order")!;
        var table = graph.AddNode(NodeKind.Table, "table:orders", "orders");
        var package = graph.AddNode(NodeKind.ExternalDependency, "nuget:Dapper", "Dapper", subkind: "nuget");
        graph.AddOccurrence(order.Id, EdgeKind.Writes, table.Id, TestGraphs.EvidenceAt("o.cs", 9, "write"));
        graph.AddOccurrence(store.Id, EdgeKind.Writes, table.Id, TestGraphs.EvidenceAt("s.cs", 9, "write"));
        graph.AddOccurrence(graph.FindByKey(NodeKind.Project, "proj:App.csproj")!.Id, EdgeKind.DependsOn, package.Id, TestGraphs.EvidenceAt("App.csproj", 3, "pkg"));

        var result = Evaluate(graph, """
            version: 1
            rules:
              - id: DATA001
                relationship: writes
                source: { namespace: "*", exclude: { namespace: App.Infrastructure } }
                target: { table: orders }
              - id: PKG001
                source: { project: App }
                target: { package: Dap* }
            """);

        Assert.Equal(["DATA001", "PKG001"], result.Findings.Select(f => f.RuleId).Order(StringComparer.Ordinal));
        Assert.Contains("Order depends on table orders", result.Findings.Single(f => f.RuleId == "DATA001").Message, StringComparison.Ordinal);
        Assert.Contains("project App depends on package Dapper", result.Findings.Single(f => f.RuleId == "PKG001").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Exemptions_hide_violations_until_they_expire()
    {
        var graph = Layers();
        const string Rules = """
            version: 1
            rules:
              - id: ARCH001
                source: { namespace: "App.Domain" }
                target: { namespace: "App.Infrastructure" }
            exemptions:
              - rule: ARCH001
                source: { type: Order }
                target: { type: SqlStore }
                reason: Moving in Q1
                expires: {0}
            """;

        var active = Evaluate(graph, Rules.Replace("{0}", "2027-03-31", StringComparison.Ordinal));
        var expired = Evaluate(graph, Rules.Replace("{0}", "2026-12-01", StringComparison.Ordinal));

        Assert.Empty(active.Findings);
        Assert.Equal(1, active.Exempted);
        Assert.Equal(["ARCH001", "SL-GOV-001"], expired.Findings.Select(f => f.RuleId).Order(StringComparer.Ordinal));
        Assert.Contains("expired on 2026-12-01", expired.Findings.Single(f => f.RuleId == "SL-GOV-001").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Exemptions_by_finding_id_and_unused_exemptions()
    {
        var graph = Layers();
        var rules = """
            version: 1
            rules:
              - id: ARCH001
                source: { namespace: "App.Domain" }
                target: { namespace: "App.Infrastructure" }
            """;
        var id = Evaluate(graph, rules).Findings.Single().Id;

        var result = Evaluate(graph, rules + $"""

            exemptions:
              - rule: ARCH001
                finding: {id}
                reason: Accepted
              - rule: ARCH001
                source: {"{"} type: Ghost {"}"}
                reason: Old
            """);

        var unused = Assert.Single(result.Findings);
        Assert.Equal(("SL-GOV-002", Severity.Info), (unused.RuleId, unused.Severity));
        Assert.Equal(1, result.Exempted);
    }

    [Fact]
    public void No_cycles_rules_reuse_cycle_detection_at_the_chosen_scope()
    {
        var graph = Layers();
        var store = graph.FindByKey(NodeKind.Class, "App|T:App.Infrastructure.SqlStore")!;
        var order = graph.FindByKey(NodeKind.Class, "App|T:App.Domain.Order")!;
        TestGraphs.Uses(graph, store, order, 50);

        var result = Evaluate(graph, """
            version: 1
            rules:
              - id: CYC001
                type: no_cycles
                scope: namespace
                severity: critical
            """);

        var finding = Assert.Single(result.Findings);
        Assert.Equal(("CYC001", Severity.Critical), (finding.RuleId, finding.Severity));
    }

    [Fact]
    public void Project_references_only_count_for_project_level_selectors()
    {
        var graph = Layers();
        var other = graph.AddNode(NodeKind.Project, "proj:Lib.csproj", "Lib");
        graph.AddOccurrence(graph.FindByKey(NodeKind.Project, "proj:App.csproj")!.Id, EdgeKind.DependsOn, other.Id, TestGraphs.EvidenceAt("App.csproj", 4, "ref"));

        var byProject = Evaluate(graph, "version: 1\nrules: [{ id: P1, source: { project: App }, target: { project: Lib } }]");
        var byNamespace = Evaluate(graph, "version: 1\nrules: [{ id: P2, source: { namespace: \"App.*\" }, target: { project: Lib } }]");

        Assert.Single(byProject.Findings);
        Assert.Empty(byNamespace.Findings);
    }

    [Fact]
    public void Finding_ids_are_stable()
    {
        const string Rules = """
            version: 1
            rules:
              - id: ARCH001
                source: { namespace: "App.Domain" }
                target: { namespace: "App.Infrastructure" }
            """;

        Assert.Equal(Evaluate(Layers(), Rules).Findings.Single().Id, Evaluate(Layers(), Rules).Findings.Single().Id);
    }

    private static PolicyResult Evaluate(ArchitectureGraph graph, string text)
    {
        var (policy, hash) = PolicyLoader.Parse(text);
        return PolicyEvaluator.Evaluate(graph, policy, hash, Today);
    }

    private static ArchitectureGraph Layers()
    {
        var graph = new ArchitectureGraph();
        var order = TestGraphs.Type(graph, "App.Domain", "Order");
        var store = TestGraphs.Type(graph, "App.Infrastructure", "SqlStore");
        var controller = TestGraphs.Type(graph, "App.Web", "Controller");
        TestGraphs.Uses(graph, order, store, 1);
        TestGraphs.Uses(graph, order, store, 2);
        TestGraphs.Uses(graph, controller, order, 3);
        TestGraphs.Uses(graph, controller, store, 4);
        return graph;
    }
}
