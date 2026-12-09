using System.Globalization;

namespace Seamline.Distributed;

public sealed record NetworkAssumptions
{
    public double RoundTripMs { get; init; } = 2;
    public double RoundTripP99Ms { get; init; } = 25;
    public int LoopIterations { get; init; } = 10;
    public double ServiceAvailability { get; init; } = 0.9995;
    public double CallFailureRate { get; init; } = 0.0001;
    public double LatencyBudgetMs { get; init; } = 100;
    public double AvailabilityTarget { get; init; } = 0.999;

    public static readonly NetworkAssumptions Default = new();

    public static IReadOnlyList<string> Keys { get; } = ["rtt", "rtt-p99", "loop-iterations", "availability", "call-failure-rate", "latency-budget", "availability-target"];

    public NetworkAssumptions With(string key, string value)
    {
        if (!double.TryParse(value.Trim().TrimEnd('%').Replace("ms", "", StringComparison.OrdinalIgnoreCase), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            throw new ArgumentException($"'{value}' is not a number for {key}.");
        }

        var ratio = value.Trim().EndsWith('%') ? number / 100 : number;
        return key.Trim().ToLowerInvariant() switch
        {
            "rtt" => this with { RoundTripMs = Positive(number, key) },
            "rtt-p99" => this with { RoundTripP99Ms = Positive(number, key) },
            "loop-iterations" => this with { LoopIterations = (int)Math.Max(1, Math.Round(number)) },
            "availability" => this with { ServiceAvailability = Probability(ratio, key) },
            "call-failure-rate" => this with { CallFailureRate = Probability(ratio, key) },
            "latency-budget" => this with { LatencyBudgetMs = Positive(number, key) },
            "availability-target" => this with { AvailabilityTarget = Probability(ratio, key) },
            _ => throw new ArgumentException($"Unknown assumption '{key}'. Use one of: {string.Join(", ", Keys)}."),
        };
    }

    public static NetworkAssumptions Parse(IEnumerable<string> pairs)
    {
        var result = Default;
        foreach (var pair in pairs)
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                throw new ArgumentException($"'{pair}' is not key=value.");
            }

            result = result.With(pair[..separator], pair[(separator + 1)..]);
        }

        return result;
    }

    private static double Positive(double value, string key) =>
        value > 0 ? value : throw new ArgumentException($"{key} must be greater than zero.");

    private static double Probability(double value, string key) =>
        value is >= 0 and <= 1 ? value : throw new ArgumentException($"{key} must be between 0 and 1, or a percentage.");
}
