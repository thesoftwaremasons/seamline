namespace Seamline.Migration;

public sealed record PlanStep(
    int Order,
    string Phase,
    string Title,
    string Pattern,
    string Why,
    IReadOnlyList<string> Tasks,
    string Effort,
    string Rollback,
    string Observability,
    IReadOnlyList<string> Findings);

public sealed record MigrationPlan(
    string Module,
    ReadinessAssessment Readiness,
    IReadOnlyList<PlanStep> Steps,
    IReadOnlyList<string> Testing,
    IReadOnlyList<string> Risks,
    string Caveat)
{
    public const string CaveatText =
        "This plan is generated from static evidence and configurable heuristics. It does not change code, and every step needs review by the people who own the module.";
}

public sealed record RankedExtraction(int Rank, string Module, string MatchedBy, int Score, string Band, IReadOnlyList<string> Blockers, int Steps);
