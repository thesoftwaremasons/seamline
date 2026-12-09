namespace Seamline.Graph.Model;

public enum NodeKind
{
    Workspace,
    Solution,
    Project,
    Assembly,
    Namespace,
    Class,
    Interface,
    Method,
    ExternalDependency,
    UnresolvedSymbol,
    Table,
}

public enum EdgeKind
{
    DependsOn,
    References,
    Inherits,
    Implements,
    Calls,
    Reads,
    Writes,
}

public enum Resolution
{
    Resolved,
    Ambiguous,
    Unresolved,
}

public enum UnresolvedReason
{
    ProjectNotLoaded,
    MissingReference,
    CompilationError,
    AmbiguousOverload,
    DynamicDispatch,
    Reflection,
    DelegateTargetUnknown,
    ConditionalCompilation,
    UnsupportedConstruct,
    ExternalRuntimeOnly,
}

public enum Confidence
{
    Unknown,
    Low,
    Medium,
    High,
    Certain,
    Asserted,
}

public enum EvidenceCategory
{
    CompilerResolved,
    ConfigurationDerived,
    DatabaseDerived,
    RuntimeObserved,
    HistoricallyInferred,
    HeuristicallyInferred,
    AiSuggested,
    UserDefined,
    Unknown,
}
