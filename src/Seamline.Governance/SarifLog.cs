using System.Text.Json.Nodes;
using Seamline.Findings;
using Seamline.Graph.Model;

namespace Seamline.Governance;

public sealed record SarifRule(string Id, string Name, string Description);

public static class SarifLog
{
    private const int MaxRelatedLocations = 20;

    public static JsonObject Create(
        IReadOnlyList<Finding> findings,
        Func<string, SourceLocation?> locate,
        Func<string, string> uri,
        string fallbackUri,
        IReadOnlyDictionary<string, SarifRule> rules,
        IReadOnlySet<string>? baseline,
        string version)
    {
        var ruleIds = findings.Select(f => f.RuleId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var ruleIndex = ruleIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i, StringComparer.Ordinal);
        var driverRules = new JsonArray();
        foreach (var id in ruleIds)
        {
            var first = findings.First(f => f.RuleId == id);
            var rule = rules.GetValueOrDefault(id) ?? new SarifRule(id, first.Title, first.Explanation);
            driverRules.Add(new JsonObject
            {
                ["id"] = id,
                ["name"] = rule.Name,
                ["shortDescription"] = new JsonObject { ["text"] = rule.Name },
                ["fullDescription"] = new JsonObject { ["text"] = rule.Description },
                ["help"] = new JsonObject { ["text"] = first.Remediation ?? rule.Description },
                ["defaultConfiguration"] = new JsonObject { ["level"] = Level(first.Severity) },
                ["properties"] = new JsonObject { ["category"] = first.Category },
            });
        }

        var results = new JsonArray();
        foreach (var finding in findings.OrderBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal))
        {
            var locations = finding.Evidence.Select(locate).OfType<SourceLocation>().Distinct().ToList();
            var primary = locations.Count > 0 ? Location(uri(locations[0].File), locations[0]) : Location(fallbackUri, null);
            var result = new JsonObject
            {
                ["ruleId"] = finding.RuleId,
                ["ruleIndex"] = ruleIndex[finding.RuleId],
                ["level"] = Level(finding.Severity),
                ["message"] = new JsonObject { ["text"] = finding.Message },
                ["locations"] = new JsonArray(primary),
                ["partialFingerprints"] = new JsonObject { ["seamlineFindingId/v1"] = finding.Id },
                ["properties"] = new JsonObject
                {
                    ["severity"] = WireName.Of(finding.Severity),
                    ["confidence"] = WireName.Of(finding.Confidence),
                },
            };
            if (locations.Count > 1)
            {
                var related = new JsonArray();
                foreach (var (location, i) in locations.Skip(1).Take(MaxRelatedLocations).Select((l, i) => (l, i + 1)))
                {
                    var item = Location(uri(location.File), location);
                    item["id"] = i;
                    related.Add(item);
                }

                result["relatedLocations"] = related;
            }

            if (baseline is not null)
            {
                result["baselineState"] = baseline.Contains(finding.Id) ? "unchanged" : "new";
            }

            results.Add(result);
        }

        return new JsonObject
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new JsonArray(new JsonObject
            {
                ["tool"] = new JsonObject
                {
                    ["driver"] = new JsonObject
                    {
                        ["name"] = "Seamline",
                        ["version"] = version,
                        ["informationUri"] = "https://github.com/thesoftwaremasons/seamline",
                        ["rules"] = driverRules,
                    },
                },
                ["results"] = results,
            }),
        };
    }

    public static string Level(Severity severity) => severity switch
    {
        Severity.Critical or Severity.Major => "error",
        Severity.Minor => "warning",
        _ => "note",
    };

    private static JsonObject Location(string uri, SourceLocation? location)
    {
        var physical = new JsonObject
        {
            ["artifactLocation"] = new JsonObject { ["uri"] = uri.Replace('\\', '/') },
            ["region"] = location is null
                ? new JsonObject { ["startLine"] = 1 }
                : new JsonObject
                {
                    ["startLine"] = location.StartLine,
                    ["startColumn"] = location.StartColumn,
                    ["endLine"] = location.EndLine,
                    ["endColumn"] = location.EndColumn,
                },
        };
        return new JsonObject { ["physicalLocation"] = physical };
    }
}
