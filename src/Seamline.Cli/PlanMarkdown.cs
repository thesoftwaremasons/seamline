using System.Text;
using Seamline.Migration;
using static System.FormattableString;

namespace Seamline.Cli;

internal static class PlanMarkdown
{
    public static string Render(IReadOnlyList<RankedExtraction> ranking, IReadOnlyList<MigrationPlan> plans)
    {
        var text = new StringBuilder();
        if (ranking.Count > 1)
        {
            text.AppendLine("# Proposed extraction order").AppendLine();
            text.AppendLine("| # | Module | Readiness | Band | Blockers | Steps |").AppendLine("|---|---|---|---|---|---|");
            foreach (var r in ranking)
            {
                text.AppendLine(Invariant($"| {r.Rank} | {r.Module} | {r.Score}/100 | {Band(r.Band)} | {r.Blockers.Count} | {r.Steps} |"));
            }

            text.AppendLine();
        }

        foreach (var plan in plans)
        {
            Plan(text, plan, ranking.Count > 1 ? "##" : "#");
        }

        return text.ToString();
    }

    public static string Band(string band) => band switch
    {
        "ready" => "ready",
        "needs_preparation" => "needs preparation",
        _ => "not ready",
    };

    private static void Plan(StringBuilder text, MigrationPlan plan, string heading)
    {
        var r = plan.Readiness;
        text.AppendLine(Invariant($"{heading} Migration plan: {plan.Module}")).AppendLine();
        text.AppendLine(Invariant($"**Readiness {r.Score}/100, {Band(r.Band)}.**")).AppendLine();
        text.AppendLine("| Factor | Score | Weight | Evidence |").AppendLine("|---|---|---|---|");
        foreach (var f in r.Factors)
        {
            text.AppendLine(Invariant($"| {f.Name} | {(f.Score is { } s ? $"{s * 100:0}%" : "not scored")} | {f.Weight:0.#} | {Cell(f.Detail)} |"));
        }

        text.AppendLine();
        if (r.Blockers.Count > 0)
        {
            text.AppendLine("Blockers:").AppendLine();
            foreach (var b in r.Blockers)
            {
                text.AppendLine(Invariant($"- {b}"));
            }

            text.AppendLine();
        }

        foreach (var phase in plan.Steps.GroupBy(s => s.Phase))
        {
            text.AppendLine(Invariant($"{heading}# {char.ToUpperInvariant(phase.Key[0])}{phase.Key[1..]}")).AppendLine();
            foreach (var step in phase)
            {
                text.AppendLine(Invariant($"**{step.Order}. {step.Title}** ({step.Pattern}, effort {step.Effort})")).AppendLine();
                text.AppendLine(step.Why).AppendLine();
                foreach (var task in step.Tasks)
                {
                    text.AppendLine(Invariant($"- {task}"));
                }

                text.AppendLine().AppendLine(Invariant($"Rollback: {step.Rollback} Observability: {step.Observability}")).AppendLine();
            }
        }

        if (plan.Testing.Count > 0)
        {
            text.AppendLine(Invariant($"{heading}# Testing")).AppendLine();
            foreach (var t in plan.Testing)
            {
                text.AppendLine(Invariant($"- {t}"));
            }

            text.AppendLine();
        }

        text.AppendLine(Invariant($"_{plan.Caveat}_")).AppendLine();
    }

    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal);
}
