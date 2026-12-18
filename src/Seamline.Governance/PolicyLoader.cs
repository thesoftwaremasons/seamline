using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Seamline.Governance;

public static class PolicyLoader
{
    private static readonly HashSet<string> Severities = ["info", "minor", "major", "critical"];
    private static readonly HashSet<string> Types = ["dependency", "no_cycles"];
    private static readonly HashSet<string> Actions = ["deny", "only"];
    private static readonly HashSet<string> Scopes = ["project", "namespace", "type"];

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    public static (Policy Policy, string Hash) Load(string path) => Parse(File.ReadAllText(path), Path.GetFileName(path));

    public static (Policy Policy, string Hash) Parse(string text, string name = "policy")
    {
        Policy? policy;
        try
        {
            policy = Deserializer.Deserialize<Policy>(text);
        }
        catch (YamlException ex)
        {
            var reason = ex.InnerException?.Message ?? ex.Message;
            throw new PolicyException($"{name} line {ex.Start.Line}: {reason}");
        }

        if (policy is null)
        {
            throw new PolicyException($"{name} is empty.");
        }

        Validate(policy, name);
        var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))));
        return (policy, hash);
    }

    public static DateOnly? Expiry(Exemption exemption) =>
        exemption.Expires is null ? null : DateOnly.ParseExact(exemption.Expires, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void Validate(Policy policy, string name)
    {
        var errors = new List<string>();
        if (policy.Version != 1)
        {
            errors.Add("version must be 1.");
        }

        if (policy.Rules.Count == 0)
        {
            errors.Add("rules is empty.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (rule, index) in policy.Rules.Select((r, i) => (r, i + 1)))
        {
            var label = string.IsNullOrWhiteSpace(rule.Id) ? $"rule {index}" : rule.Id;
            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                errors.Add($"{label} has no id.");
            }
            else if (!ids.Add(rule.Id))
            {
                errors.Add($"{label} is defined twice.");
            }
            else if (rule.Id.StartsWith("SL-", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{label}: the SL- prefix is reserved for built-in rules.");
            }

            Check(errors, label, "severity", rule.Severity, Severities);
            Check(errors, label, "type", rule.Type, Types);
            if (rule.Type == "dependency")
            {
                Check(errors, label, "action", rule.Action, Actions);
                Check(errors, label, "relationship", rule.Relationship, PolicyEvaluator.Relationships.Keys);
                if (rule.Source is null || rule.Source.IsEmpty)
                {
                    errors.Add($"{label} needs a source selector.");
                }

                if (rule.Target is null || rule.Target.IsEmpty)
                {
                    errors.Add($"{label} needs a target selector.");
                }
            }
            else if (rule.Type == "no_cycles")
            {
                Check(errors, label, "scope", rule.Scope, Scopes);
            }
        }

        foreach (var (exemption, index) in policy.Exemptions.Select((e, i) => (e, i + 1)))
        {
            var label = $"exemption {index}";
            if (!ids.Contains(exemption.Rule))
            {
                errors.Add($"{label} refers to rule '{exemption.Rule}', which the policy does not define.");
            }

            if (string.IsNullOrWhiteSpace(exemption.Reason))
            {
                errors.Add($"{label} needs a reason.");
            }

            if (exemption.Finding is null && (exemption.Source is null || exemption.Source.IsEmpty))
            {
                errors.Add($"{label} needs a finding id or a source selector.");
            }

            if (exemption.Expires is not null && !DateOnly.TryParseExact(exemption.Expires, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                errors.Add($"{label}: expires must be a date such as 2027-03-31.");
            }
        }

        if (errors.Count > 0)
        {
            throw new PolicyException($"{name} is not a valid policy:{Environment.NewLine}  " + string.Join(Environment.NewLine + "  ", errors));
        }
    }

    private static void Check(List<string> errors, string label, string field, string value, IEnumerable<string> allowed)
    {
        if (!allowed.Contains(value, StringComparer.Ordinal))
        {
            errors.Add($"{label}: {field} '{value}' must be one of {string.Join(", ", allowed)}.");
        }
    }
}
