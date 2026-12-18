namespace Seamline.Governance;

public sealed class Policy
{
    public int Version { get; set; }

    public string? Name { get; set; }

    public List<PolicyRule> Rules { get; set; } = [];

    public List<Exemption> Exemptions { get; set; } = [];
}

public sealed class PolicyRule
{
    public string Id { get; set; } = string.Empty;

    public string? Name { get; set; }

    public string? Description { get; set; }

    public string Severity { get; set; } = "major";

    public string Type { get; set; } = "dependency";

    public Selector? Source { get; set; }

    public Selector? Target { get; set; }

    public string Relationship { get; set; } = "depends_on";

    public string Action { get; set; } = "deny";

    public string Scope { get; set; } = "namespace";

    public string Title => Name ?? Id;
}

public sealed class Selector
{
    public string? Project { get; set; }

    public string? Namespace { get; set; }

    public string? Type { get; set; }

    public string? Table { get; set; }

    public string? Package { get; set; }

    public Selector? Exclude { get; set; }

    public bool IsCodeLevel => Namespace is not null || Type is not null || (Exclude?.IsCodeLevel ?? false);

    public bool IsEmpty => Project is null && Namespace is null && Type is null && Table is null && Package is null;

    public override string ToString() =>
        string.Join(", ", new[] { ("project", Project), ("namespace", Namespace), ("type", Type), ("table", Table), ("package", Package) }
            .Where(p => p.Item2 is not null)
            .Select(p => $"{p.Item1} {p.Item2}"))
        + (Exclude is null ? string.Empty : $" except {Exclude}");
}

public sealed class Exemption
{
    public string Rule { get; set; } = string.Empty;

    public string? Finding { get; set; }

    public Selector? Source { get; set; }

    public Selector? Target { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string? Expires { get; set; }
}

public sealed class PolicyException(string message) : Exception(message);
