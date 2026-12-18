using Seamline.Findings;
using Seamline.Governance;
using Seamline.Graph.Model;

namespace Seamline.UnitTests;

public class SarifLogTests
{
    private static Finding Finding(string id, string rule, Severity severity, params string[] evidence) => new(
        id, rule, "Title", "structure", severity, Confidence.High, new FindingSubjects([], []), evidence, EvidenceMode.Disjunctive,
        $"Message {id}", "Why", new Dictionary<string, object>(), [])
    { Remediation = "Fix it" };

    [Fact]
    public void Writes_rules_results_locations_and_baseline_state()
    {
        var locations = new Dictionary<string, SourceLocation>
        {
            ["e_1"] = new("src/A.cs", 3, 5, 3, 9),
            ["e_2"] = new("src/B.cs", 7, 1, 8, 2),
        };
        var findings = new[] { Finding("f_1", "SL-CYCLE-001", Severity.Major, "e_1", "e_2"), Finding("f_2", "ARCH001", Severity.Info) };

        var log = SarifLog.Create(
            findings,
            id => locations.GetValueOrDefault(id),
            file => "app/" + file,
            "app/App.sln",
            new Dictionary<string, SarifRule> { ["ARCH001"] = new("ARCH001", "Domain isolation", "Domain must not use infrastructure.") },
            new HashSet<string> { "f_1" },
            "0.1.0");

        var run = log["runs"]![0]!;
        Assert.Equal("2.1.0", log["version"]!.GetValue<string>());
        Assert.Equal(["ARCH001", "SL-CYCLE-001"], run["tool"]!["driver"]!["rules"]!.AsArray().Select(r => r!["id"]!.GetValue<string>()));
        var results = run["results"]!.AsArray();
        var cycle = results.Single(r => r!["ruleId"]!.GetValue<string>() == "SL-CYCLE-001")!;
        Assert.Equal(("error", 1, "unchanged"), (cycle["level"]!.GetValue<string>(), cycle["ruleIndex"]!.GetValue<int>(), cycle["baselineState"]!.GetValue<string>()));
        Assert.Equal("app/src/A.cs", cycle["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]!.GetValue<string>());
        Assert.Equal(7, cycle["relatedLocations"]![0]!["physicalLocation"]!["region"]!["startLine"]!.GetValue<int>());
        Assert.Equal("f_1", cycle["partialFingerprints"]!["seamlineFindingId/v1"]!.GetValue<string>());
        var policy = results.Single(r => r!["ruleId"]!.GetValue<string>() == "ARCH001")!;
        Assert.Equal(("note", "new", "app/App.sln"), (policy["level"]!.GetValue<string>(), policy["baselineState"]!.GetValue<string>(), policy["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"]!.GetValue<string>()));
    }
}
