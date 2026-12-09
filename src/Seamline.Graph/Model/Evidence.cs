namespace Seamline.Graph.Model;

public sealed record EvidenceProducer(string Adapter, string Version);

public sealed record Evidence(
    string Id,
    EvidenceCategory Category,
    string Method,
    EvidenceProducer Producer,
    SourceLocation? Location,
    string Subject,
    IReadOnlyDictionary<string, string>? Detail = null)
{
    public static Confidence DefaultConfidence(EvidenceCategory category) => category switch
    {
        EvidenceCategory.CompilerResolved => Confidence.Certain,
        EvidenceCategory.ConfigurationDerived => Confidence.High,
        EvidenceCategory.DatabaseDerived => Confidence.High,
        EvidenceCategory.RuntimeObserved => Confidence.High,
        EvidenceCategory.HistoricallyInferred => Confidence.Medium,
        EvidenceCategory.HeuristicallyInferred => Confidence.Medium,
        EvidenceCategory.AiSuggested => Confidence.Low,
        EvidenceCategory.UserDefined => Confidence.Asserted,
        _ => Confidence.Unknown,
    };
}
