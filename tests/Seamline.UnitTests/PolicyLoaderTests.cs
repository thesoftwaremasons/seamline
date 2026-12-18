using Seamline.Governance;

namespace Seamline.UnitTests;

public class PolicyLoaderTests
{
    [Fact]
    public void Reads_rules_selectors_and_exemptions()
    {
        var (policy, hash) = PolicyLoader.Parse("""
            version: 1
            rules:
              - id: ARCH001
                name: Domain isolation
                source: { namespace: "*.Domain.*" }
                target: { namespace: "*.Infrastructure.*", exclude: { type: "*Options" } }
              - id: ARCH002
                type: no_cycles
                scope: project
                severity: critical
            exemptions:
              - rule: ARCH001
                source: { type: LegacyMapper }
                reason: Being removed
                expires: 2027-03-31
            """);

        Assert.Equal(["ARCH001", "ARCH002"], policy.Rules.Select(r => r.Id));
        Assert.Equal("*Options", policy.Rules[0].Target!.Exclude!.Type);
        Assert.Equal(("dependency", "deny", "depends_on", "major"), (policy.Rules[0].Type, policy.Rules[0].Action, policy.Rules[0].Relationship, policy.Rules[0].Severity));
        Assert.Equal(new DateOnly(2027, 3, 31), PolicyLoader.Expiry(policy.Exemptions[0]));
        Assert.StartsWith("sha256:", hash, StringComparison.Ordinal);
    }

    [Fact]
    public void Accepts_json()
    {
        var (policy, _) = PolicyLoader.Parse("""{ "version": 1, "rules": [ { "id": "A", "source": { "project": "X" }, "target": { "project": "Y" } } ] }""");

        Assert.Equal("Y", policy.Rules[0].Target!.Project);
    }

    [Theory]
    [InlineData("version: 2\nrules: [{ id: A, source: { project: X }, target: { project: Y } }]", "version must be 1")]
    [InlineData("version: 1\nrules: [{ id: A, severity: huge, source: { project: X }, target: { project: Y } }]", "severity 'huge'")]
    [InlineData("version: 1\nrules: [{ id: A, source: { project: X } }]", "needs a target selector")]
    [InlineData("version: 1\nrules: [{ id: SL-X, source: { project: X }, target: { project: Y } }]", "reserved")]
    [InlineData("version: 1\nrules: [{ id: A, type: no_cycles, scope: method }]", "scope 'method'")]
    [InlineData("version: 1\nrules: [{ id: A, relationship: knows, source: { project: X }, target: { project: Y } }]", "relationship 'knows'")]
    [InlineData("version: 1\nrules: [{ id: A, source: { project: X }, target: { project: Y } }, { id: A, source: { project: X }, target: { project: Y } }]", "defined twice")]
    [InlineData("version: 1\nrules: [{ id: A, source: { project: X }, target: { project: Y } }]\nexemptions: [{ rule: B, source: { project: X }, reason: r }]", "does not define")]
    [InlineData("version: 1\nrules: [{ id: A, source: { project: X }, target: { project: Y } }]\nexemptions: [{ rule: A, source: { project: X }, reason: r, expires: soon }]", "expires must be a date")]
    [InlineData("version: 1\nrules: [{ id: A, source: { project: X }, target: { project: Y } }]\nexemptions: [{ rule: A, source: { project: X } }]", "needs a reason")]
    public void Reports_every_problem_in_an_invalid_policy(string text, string expected)
    {
        var error = Assert.Throws<PolicyException>(() => PolicyLoader.Parse(text, "p.yaml"));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reports_the_line_of_a_yaml_error()
    {
        var error = Assert.Throws<PolicyException>(() => PolicyLoader.Parse("version: 1\nrules:\n  - id: A\n    colour: blue\n", "p.yaml"));

        Assert.StartsWith("p.yaml line 4", error.Message, StringComparison.Ordinal);
    }
}
