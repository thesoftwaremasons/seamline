using System.Security.Cryptography;
using System.Text;

namespace Seamline.Graph.Model;

public static class StableId
{
    public static string ForNode(NodeKind kind, string key) => Hash("n_", WireName.Of(kind), key);

    public static string ForEdge(string source, EdgeKind kind, string target, string discriminator = "") =>
        Hash("r_", source, WireName.Of(kind), target, discriminator);

    public static string ForEvidence(string method, SourceLocation? location, string subject) =>
        Hash("e_", method, location?.ToString() ?? string.Empty, location is null ? string.Empty : $"{location.EndLine}:{location.EndColumn}", subject);

    public static string ForFinding(string ruleId, IEnumerable<string> subjectIds) =>
        Hash("f_", [ruleId, .. subjectIds.Order(StringComparer.Ordinal)]);

    public static string Hash(string prefix, params string[] parts)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts)));
        return prefix + Convert.ToHexStringLower(bytes, 0, 8);
    }
}
