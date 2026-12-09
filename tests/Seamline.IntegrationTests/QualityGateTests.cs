using Seamline.Cli;
using Seamline.Findings;
using Seamline.Graph.Model;

namespace Seamline.IntegrationTests;

public sealed class QualityGateTests
{
    private static Finding Finding(string id, Severity severity, string message = "Cycle") => new(
        id, "SL-CYCLE-001", "Cycle", "structure", severity, Confidence.High,
        new FindingSubjects([], []), ["e_1"], EvidenceMode.Conjunctive, message, "", new Dictionary<string, object>(), []);

    [Fact]
    public void FailsOnFindingsAtOrAboveTheThreshold()
    {
        var result = QualityGate.Evaluate([Finding("f_1", Severity.Major), Finding("f_2", Severity.Minor), Finding("f_3", Severity.Critical)], new HashSet<string>(), Severity.Major);
        Assert.False(result.Passed);
        Assert.Equal(["f_3", "f_1"], result.Blocking.Select(f => f.Id));
        Assert.Equal(1, result.BelowThreshold);
    }

    [Fact]
    public void IgnoresFindingsAlreadyInTheBaseline()
    {
        var result = QualityGate.Evaluate([Finding("f_1", Severity.Major)], new HashSet<string> { "f_1" }, Severity.Major);
        Assert.True(result.Passed);
        Assert.Equal(1, result.Known);
    }

    [Fact]
    public void WritesGitHubAnnotationsWithEscapedText()
    {
        var location = new SourceLocation("src/A.cs", 12, 5, 12, 9);
        var annotation = QualityGate.Annotation(Finding("f_1", Severity.Major, "50% of calls\nfail"), _ => location, "app");
        Assert.Equal("::error file=app/src/A.cs,line=12,col=5,title=SL-CYCLE-001::50%25 of calls%0Afail", annotation);
    }

    [Fact]
    public void MarksMinorFindingsAsWarnings()
    {
        var annotation = QualityGate.Annotation(Finding("f_1", Severity.Minor), _ => null, ".");
        Assert.Equal("::warning title=SL-CYCLE-001::Cycle", annotation);
    }
}
