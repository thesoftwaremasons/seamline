using Seamline.Analysis.DotNet;
using Seamline.Findings;
using Seamline.Graph.Metrics;
using Seamline.Graph.Model;

namespace Seamline.IntegrationTests;

public class PlantedFactsTests
{
    public static TheoryData<AnalysisMode> Modes => [AnalysisMode.Safe, AnalysisMode.Trusted];

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Detects_the_planted_namespace_cycles(AnalysisMode mode)
    {
        var (_, findings) = await Fixture.AnalyzeAsync(mode);

        var cycles = findings.Findings.Where(f => f.RuleId == "SL-CYCLE-001").Select(f => (int)f.Metrics["cycleSize"]).Order();

        Assert.Equal([2, 3], cycles);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Detects_the_order_and_loyalty_type_cycles(AnalysisMode mode)
    {
        var (_, findings) = await Fixture.AnalyzeAsync(mode);

        var cycles = findings.Findings.Where(f => f.RuleId == "SL-CYCLE-002").Select(f => f.Message).ToList();

        Assert.Equal(2, cycles.Count);
        Assert.Contains(cycles, m => m.Contains("Order", StringComparison.Ordinal) && m.Contains("OrderLine", StringComparison.Ordinal));
        Assert.Contains(cycles, m => m.Contains("LoyaltyNotifier", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Links_interface_calls_to_the_declared_member()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var edge = result.Graph.Edge("OrderService.PlaceAsync", EdgeKind.Calls, "IPaymentGateway.Charge");

        Assert.Equal("interface", edge.Attributes["dispatch"]);
        Assert.Equal(true, edge.Attributes["isAsync"]);
        Assert.Equal(2, result.Graph.Edges.Count(e => e.Kind == EdgeKind.Implements && result.Graph.GetNode(e.Target).Name == "IPaymentGateway"));
    }

    [Fact]
    public async Task Reports_reflection_and_dynamic_calls_as_unresolved()
    {
        var (result, findings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var reasons = result.Graph.Edges.Where(e => e.Source == result.Graph.Node("PluginLoader.Load").Id || e.Source == result.Graph.Node("PluginLoader.Describe").Id)
            .Select(e => e.UnresolvedReason)
            .Order();

        Assert.Equal([UnresolvedReason.DynamicDispatch, UnresolvedReason.Reflection], reasons);
        Assert.Equal(2, findings.Findings.Count(f => f.RuleId == "SL-DYN-001"));
    }

    [Fact]
    public async Task Excludes_code_under_inactive_conditional_compilation()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        Assert.DoesNotContain(result.Graph.Nodes, n => n.Name.Contains("Legacy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Merges_a_partial_class_into_one_node_with_two_locations()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var order = result.Graph.Node("Order");

        Assert.Equal(2, order.Locations.Count);
    }

    [Fact]
    public async Task Points_generic_and_extension_calls_at_their_definitions()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var get = result.Graph.Node("Repository.Get");
        var collapse = result.Graph.Edge("CustomerProfile.get_DisplayName", EdgeKind.Calls, "TextExtensions.CollapseWhitespace");

        Assert.Equal(2, result.Graph.Edges.Count(e => e.Kind == EdgeKind.Calls && e.Target == get.Id));
        Assert.Equal("static", collapse.Attributes["dispatch"]);
    }

    [Fact]
    public async Task Records_loop_depth_for_calls_inside_loops()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var reserve = result.Graph.Edge("OrderService.PlaceAsync", EdgeKind.Calls, "IInventoryService.Reserve");
        var price = result.Graph.Edge("Order.get_Total", EdgeKind.Calls, "OrderLine.get_Price");

        Assert.Equal(1, reserve.Occurrences.Single().Context?.LoopDepth);
        Assert.Equal(["foreach"], reserve.Occurrences.Single().Context!.LoopKinds);
        Assert.Equal(["linq"], price.Occurrences.Single().Context!.LoopKinds);
    }

    [Fact]
    public async Task Groups_calls_between_begin_and_commit_into_one_transaction_scope()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var scopes = new[] { "Repository.Add", "IInventoryService.Reserve", "PaymentLedger.Record" }
            .Select(target => result.Graph.Edge("OrderService.Checkout", EdgeKind.Calls, target).Occurrences.Single().Context?.TransactionScope)
            .Distinct()
            .ToList();

        Assert.Single(scopes);
        Assert.NotNull(scopes[0]);
        Assert.Null(result.Graph.Edge("OrderService.Checkout", EdgeKind.Calls, "IUnitOfWork.BeginTransaction").Occurrences.Single().Context);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Keeps_analyzing_when_one_project_is_broken(AnalysisMode mode)
    {
        var (result, findings) = await Fixture.AnalyzeAsync(mode);

        Assert.Contains(findings.Findings, f => f.RuleId == "SL-COV-002" && f.Subjects.Nodes.Contains(result.Graph.Nodes.Single(n => n.Kind == NodeKind.Project && n.Name == "Shop.Broken").Id));
        Assert.Contains(result.Graph.Edges, e => e.UnresolvedReason == UnresolvedReason.MissingReference);
        Assert.Equal(8, result.Coverage.Projects.Loaded);
    }

    [Fact]
    public async Task Every_edge_and_finding_has_evidence()
    {
        var (result, findings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        Assert.All(result.Graph.Edges, e => Assert.All(e.Occurrences, o => Assert.NotNull(result.Graph.FindEvidence(o.Evidence))));
        Assert.All(findings.Findings, f => Assert.NotEmpty(f.Evidence));
    }

    [Fact]
    public async Task Shared_kernel_is_stable_and_web_host_is_unstable()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var projects = CouplingMetrics.Components(result.Graph, NodeKind.Project).ToDictionary(m => m.Name);

        Assert.Equal(0.0, projects["Shop.Shared"].Instability);
        Assert.Equal(1.0, projects["Shop.Web"].Instability);
        Assert.True(projects["Shop.Shared"].AfferentCoupling >= 4);
    }

    [Fact]
    public async Task Flags_a_query_inside_a_loop()
    {
        var (_, findings) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var finding = Assert.Single(findings.Findings, f => f.RuleId == "SL-DATA-001");

        Assert.Contains("InventoryService.Available reads stock_items inside a foreach loop", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ends_a_transaction_scope_at_a_commit_helper()
    {
        var (result, _) = await Fixture.AnalyzeAsync(AnalysisMode.Safe);

        var publish = result.Graph.Edge("OrderService.CheckoutAndNotify", EdgeKind.Calls, "PaymentLedger.Record");
        var reserve = result.Graph.Edge("OrderService.CheckoutAndNotify", EdgeKind.Calls, "IInventoryService.Reserve");

        Assert.NotNull(reserve.Occurrences.Single().Context?.TransactionScope);
        Assert.Null(publish.Occurrences.Single().Context);
    }
}
