using Seamline.Findings;
using Seamline.Graph.Model;

namespace Seamline.Cli;

internal sealed record GateResult(Severity FailOn, IReadOnlyList<Finding> Blocking, int Known, int BelowThreshold)
{
    public bool Passed => Blocking.Count == 0;
}

internal static class QualityGate
{
    public static GateResult Evaluate(IEnumerable<Finding> findings, IReadOnlySet<string> baseline, Severity failOn)
    {
        var blocking = new List<Finding>();
        var known = 0;
        var below = 0;
        foreach (var finding in findings)
        {
            if (finding.Severity < failOn)
            {
                below++;
            }
            else if (baseline.Contains(finding.Id))
            {
                known++;
            }
            else
            {
                blocking.Add(finding);
            }
        }

        return new GateResult(
            failOn,
            [.. blocking.OrderByDescending(f => f.Severity).ThenBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.Id, StringComparer.Ordinal)],
            known,
            below);
    }

    public static string Annotation(Finding finding, Func<string, SourceLocation?> locate, string sourceRoot)
    {
        var location = finding.Evidence.Select(locate).FirstOrDefault(l => l is not null);
        var level = finding.Severity >= Severity.Major ? "error" : "warning";
        var file = location is null ? null : sourceRoot is "." or "" ? location.File : $"{sourceRoot.Replace('\\', '/')}/{location.File}";
        var place = location is null ? string.Empty : $" file={Escape(file!, true)},line={location.StartLine},col={location.StartColumn},";
        var properties = location is null ? $" title={Escape(finding.RuleId, true)}" : $"{place}title={Escape(finding.RuleId, true)}";
        return $"::{level}{properties}::{Escape(finding.Message, false)}";
    }

    private static string Escape(string value, bool property)
    {
        var escaped = value.Replace("%", "%25", StringComparison.Ordinal).Replace("\r", "%0D", StringComparison.Ordinal).Replace("\n", "%0A", StringComparison.Ordinal);
        return property ? escaped.Replace(":", "%3A", StringComparison.Ordinal).Replace(",", "%2C", StringComparison.Ordinal) : escaped;
    }
}
