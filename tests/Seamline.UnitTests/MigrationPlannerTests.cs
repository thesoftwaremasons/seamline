using Seamline.Graph.Model;
using Seamline.Migration;

namespace Seamline.UnitTests;

public class MigrationPlannerTests
{
    private static readonly EvidenceProducer Producer = new("test", "0.0.0");

    [Fact]
    public void A_self_contained_project_is_ready()
    {
        var (graph, caller, callee) = TwoModules();
        Call(graph, caller, callee, 10);
        var check = Method(graph, "Stock", "Stock.Rules", "Check");
        var log = Method(graph, "Stock", "Stock.Journal", "Append");
        Call(graph, callee, check, 20);
        Call(graph, callee, log, 21);
        Call(graph, check, log, 22);
        var other = Method(graph, "Sales", "Sales.Reports", "Show");
        Call(graph, other, caller, 30);
        var audit = Method(graph, "Sales", "Sales.Audit", "Write");
        foreach (var (page, line) in new[] { ("Home", 40), ("Help", 41), ("About", 42) })
        {
            Call(graph, Method(graph, "Sales", $"Sales.{page}", "Show"), audit, line);
        }

        var plan = Plan(graph, "Stock");

        Assert.Equal("ready", plan.Readiness.Band);
        Assert.Empty(plan.Readiness.Blockers);
        Assert.Equal(["Branch by abstraction", "Strangler Fig", "Decommission"], plan.Steps.Select(s => s.Pattern));
        Assert.Equal(Enumerable.Range(1, plan.Steps.Count), plan.Steps.Select(s => s.Order));
    }

    [Fact]
    public void A_split_transaction_is_a_blocker_with_a_saga_step()
    {
        var (graph, caller, callee) = TwoModules();
        var local = Method(graph, "Sales", "Sales.Ledger", "Record");
        var scope = new CallContext(0, [], "t_1");
        Call(graph, caller, callee, 10, scope);
        Call(graph, caller, local, 11, scope);

        var plan = Plan(graph, "Stock");

        Assert.NotEqual("ready", plan.Readiness.Band);
        Assert.Contains(plan.Readiness.Blockers, b => b.Contains("opens a transaction", StringComparison.Ordinal));
        Assert.Equal(0.5, plan.Readiness.Factors.Single(f => f.Key == "transactions").Score);
        var saga = Assert.Single(plan.Steps, s => s.Pattern == "Saga with transactional outbox");
        Assert.Equal("separate data", saga.Phase);
        Assert.NotEmpty(saga.Findings);
    }

    [Fact]
    public void Shared_tables_get_an_expand_and_contract_step_each()
    {
        var (graph, caller, callee) = TwoModules();
        Call(graph, caller, callee, 10);
        foreach (var (name, line) in new[] { ("products", 1), ("prices", 3) })
        {
            var table = graph.AddNode(NodeKind.Table, $"table:{name}", name);
            Access(graph, callee, EdgeKind.Writes, table, line);
            Access(graph, caller, EdgeKind.Reads, table, line + 1);
        }

        var plan = Plan(graph, "Stock");

        Assert.Equal(["Give prices a single owner", "Give products a single owner"], plan.Steps.Where(s => s.Pattern == "Expand and contract").Select(s => s.Title).Order(StringComparer.Ordinal));
        Assert.Equal(0.5, plan.Readiness.Factors.Single(f => f.Key == "data").Score);
    }

    [Fact]
    public void A_namespace_inside_a_shared_project_must_move_first()
    {
        var (graph, caller, _) = TwoModules();
        var inner = Method(graph, "Sales", "Sales.Billing.Invoice", "Issue", "Sales.Billing");
        Call(graph, caller, inner, 10);

        var plan = Plan(graph, "Sales.Billing");

        Assert.Equal("Modular monolith", plan.Steps[0].Pattern);
        Assert.Equal(0.5, plan.Readiness.Factors.Single(f => f.Key == "deployment").Score);
    }

    [Fact]
    public void Tests_are_not_scored_without_test_projects_and_are_scored_with_them()
    {
        var (graph, caller, callee) = TwoModules();
        Call(graph, caller, callee, 10);
        Assert.Null(Plan(graph, "Stock").Readiness.Factors.Single(f => f.Key == "tests").Score);

        var test = Method(graph, "Stock.Tests", "Stock.Tests.InventoryTests", "Reserves");
        graph.FindByKey(NodeKind.Project, "proj:Stock.Tests")!.Attributes["isTest"] = true;
        Call(graph, test, callee, 20);

        Assert.Equal(1, Plan(graph, "Stock").Readiness.Factors.Single(f => f.Key == "tests").Score);
    }

    [Fact]
    public void Weights_change_the_score()
    {
        var (graph, caller, callee) = TwoModules();
        var local = Method(graph, "Sales", "Sales.Ledger", "Record");
        var scope = new CallContext(0, [], "t_1");
        Call(graph, caller, callee, 10, scope);
        Call(graph, caller, local, 11, scope);
        var module = ModuleBoundary.Resolve(graph, "Stock")!;

        var standard = ExtractionImpactAnalyzer.Analyze(graph, module, "s_test").Plan!.Readiness.Score;
        var heavy = ExtractionImpactAnalyzer.Analyze(graph, module, "s_test", weights: ReadinessWeights.Parse(["transactions=20"])).Plan!.Readiness.Score;

        Assert.True(heavy < standard);
    }

    [Theory]
    [InlineData("speed=2")]
    [InlineData("coupling")]
    [InlineData("coupling=-1")]
    [InlineData("coupling=abc")]
    public void Rejects_bad_weights(string weight) =>
        Assert.Throws<ArgumentException>(() => ReadinessWeights.Parse([weight]));

    [Fact]
    public void Rejects_all_zero_weights() =>
        Assert.Throws<ArgumentException>(() => ReadinessWeights.Parse(ReadinessWeights.Defaults.Keys.Select(k => $"{k}=0")));

    [Fact]
    public void Ranks_modules_without_blockers_first()
    {
        var (graph, caller, callee) = TwoModules();
        var ledger = Method(graph, "Ledger", "Ledger.Book", "Record");
        var scope = new CallContext(0, [], "t_1");
        Call(graph, caller, callee, 10, scope);
        Call(graph, caller, ledger, 11);
        var local = Method(graph, "Sales", "Sales.Audit", "Write");
        Call(graph, caller, local, 12, scope);

        var plans = new[] { Plan(graph, "Stock"), Plan(graph, "Ledger") };
        var ranking = MigrationPlanner.Rank(plans, new Dictionary<string, string> { ["Stock"] = "project", ["Ledger"] = "project" });

        Assert.Equal(["Ledger", "Stock"], ranking.Select(r => r.Module));
        Assert.Equal([1, 2], ranking.Select(r => r.Rank));
    }

    private static MigrationPlan Plan(ArchitectureGraph graph, string module) =>
        ExtractionImpactAnalyzer.Analyze(graph, ModuleBoundary.Resolve(graph, module)!, "s_test").Plan!;

    private static (ArchitectureGraph Graph, Node Caller, Node Callee) TwoModules()
    {
        var graph = new ArchitectureGraph();
        return (graph, Method(graph, "Sales", "Sales.Orders", "Place"), Method(graph, "Stock", "Stock.Inventory", "Reserve"));
    }

    private static Node Method(ArchitectureGraph graph, string project, string type, string name, string? ns = null)
    {
        ns ??= project;
        var projectNode = graph.AddNode(NodeKind.Project, $"proj:{project}", project);
        var nsNode = graph.AddNode(NodeKind.Namespace, $"ns:{project}:{ns}", ns, projectNode.Id);
        var typeNode = graph.AddNode(NodeKind.Class, $"{project}|T:{type}", type, nsNode.Id);
        return graph.AddNode(NodeKind.Method, $"{project}|M:{type}.{name}", $"{type}.{name}", typeNode.Id, "method");
    }

    private static void Call(ArchitectureGraph graph, Node from, Node to, int line, CallContext? context = null) =>
        graph.AddOccurrence(from.Id, EdgeKind.Calls, to.Id, Evidence(line, from, to), context);

    private static void Access(ArchitectureGraph graph, Node from, EdgeKind kind, Node table, int line) =>
        graph.AddOccurrence(from.Id, kind, table.Id, Evidence(line, from, table));

    private static Evidence Evidence(int line, Node from, Node to)
    {
        var location = new SourceLocation("a.cs", line, 1, line, 5);
        return new Evidence(StableId.ForEvidence("test", location, from.Id + to.Id), EvidenceCategory.CompilerResolved, "test", Producer, location, from.Id + to.Id);
    }
}
