using Microsoft.CodeAnalysis;

namespace Seamline.Analyzers;

internal static class Rules
{
    private const string HelpRoot = "https://github.com/thesoftwaremasons/seamline#rules";

    public static readonly DiagnosticDescriptor NamespaceCycle = new(
        "SLCYCLE001",
        "Namespace dependency cycle",
        "Namespace dependency cycle ({0} members): {1}",
        "Architecture",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Each namespace in this cycle depends, directly or transitively, on every other one, so none of them can be changed, tested or extracted independently.",
        helpLinkUri: HelpRoot,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor TypeCycle = new(
        "SLCYCLE002",
        "Type dependency cycle",
        "Type dependency cycle ({0} members): {1}",
        "Architecture",
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Each type in this cycle depends, directly or transitively, on every other one. Nested types count as part of the type that contains them.",
        helpLinkUri: HelpRoot,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor QueryInLoop = new(
        "SLDATA001",
        "Database query inside a loop",
        "{0} {1} {2} inside a {3} loop",
        "Data",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Each iteration issues its own database round trip, so the cost grows with the size of the collection. Load the rows for the whole collection in one query before the loop.",
        helpLinkUri: HelpRoot);

    public static readonly DiagnosticDescriptor DynamicInvocation = new(
        "SLDYN001",
        "Call through reflection or dynamic",
        "{0} calls {1} through {2}",
        "Architecture",
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "The call target is chosen at runtime, so this dependency is invisible to static analysis and to every metric built on it.",
        helpLinkUri: HelpRoot);
}
