using System.Globalization;

namespace Seamline.Migration;

public sealed record ReadinessFactor(string Key, string Name, double? Score, double Weight, string Detail, IReadOnlyList<string> Findings);

public sealed record ReadinessAssessment(
    int Score,
    string Band,
    IReadOnlyList<ReadinessFactor> Factors,
    IReadOnlyList<string> Blockers,
    IReadOnlyDictionary<string, double> Weights,
    IReadOnlyList<string> Assumptions);

public sealed class ReadinessWeights
{
    public static readonly IReadOnlyDictionary<string, double> Defaults = new SortedDictionary<string, double>(StringComparer.Ordinal)
    {
        ["coupling"] = 3,
        ["data"] = 3,
        ["transactions"] = 2,
        ["runtime"] = 2,
        ["tests"] = 1,
        ["deployment"] = 1,
    };

    private ReadinessWeights(IReadOnlyDictionary<string, double> values) => Values = values;

    public static ReadinessWeights Default { get; } = new(Defaults);

    public IReadOnlyDictionary<string, double> Values { get; }

    public double this[string key] => Values[key];

    public static ReadinessWeights Parse(IEnumerable<string> pairs)
    {
        var values = new SortedDictionary<string, double>(Defaults.ToDictionary(), StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            var parts = pair.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !values.ContainsKey(parts[0].ToLowerInvariant()))
            {
                throw new ArgumentException($"'{pair}' is not a readiness weight. Use key=value with one of: {string.Join(", ", Defaults.Keys)}.");
            }

            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var weight) || weight < 0 || weight > 100)
            {
                throw new ArgumentException($"Readiness weight '{parts[0]}' must be a number between 0 and 100.");
            }

            values[parts[0].ToLowerInvariant()] = weight;
        }

        return values.Values.Sum() > 0
            ? new ReadinessWeights(values)
            : throw new ArgumentException("At least one readiness weight must be above zero.");
    }
}
