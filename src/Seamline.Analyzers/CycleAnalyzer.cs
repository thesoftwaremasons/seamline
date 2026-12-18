using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Seamline.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CycleAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rules.NamespaceCycle, Rules.TypeCycle);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var types = new ConcurrentDictionary<(string, string), Location>();
            var namespaces = new ConcurrentDictionary<(string, string), Location>();
            var assembly = start.Compilation.Assembly;

            start.RegisterSyntaxNodeAction(
                node =>
                {
                    var name = (SimpleNameSyntax)node.Node;
                    if (name is IdentifierNameSyntax { IsVar: true } || TopLevel(node.ContainingSymbol) is not { } source)
                    {
                        return;
                    }

                    var symbol = node.SemanticModel.GetSymbolInfo(name, node.CancellationToken).Symbol;
                    var target = TopLevel(symbol is ITypeSymbol type ? type : symbol?.ContainingType);
                    if (target is null || SymbolEqualityComparer.Default.Equals(source, target)
                        || !SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, assembly) || target.Locations.All(l => !l.IsInSource))
                    {
                        return;
                    }

                    var location = name.GetLocation();
                    types.TryAdd((Name(source), Name(target)), location);
                    var from = Namespace(source);
                    var to = Namespace(target);
                    if (from != to)
                    {
                        namespaces.TryAdd((from, to), location);
                    }
                },
                SyntaxKind.IdentifierName,
                SyntaxKind.GenericName);

            start.RegisterCompilationEndAction(end =>
            {
                Report(end, Rules.NamespaceCycle, namespaces);
                Report(end, Rules.TypeCycle, types);
            });
        });
    }

    private static void Report(CompilationAnalysisContext context, DiagnosticDescriptor rule, ConcurrentDictionary<(string From, string To), Location> edges)
    {
        var graph = edges.Keys
            .GroupBy(e => e.From, System.StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.To).OrderBy(t => t, System.StringComparer.Ordinal).ToList(), System.StringComparer.Ordinal);

        foreach (var component in StronglyConnected(graph))
        {
            var members = new HashSet<string>(component, System.StringComparer.Ordinal);
            var walk = ShortestCycle(graph, First(component), members);
            var sites = walk.Select((n, i) => edges[(n, walk[(i + 1) % walk.Count])]).ToList();
            context.ReportDiagnostic(Diagnostic.Create(
                rule,
                sites[0],
                sites.Skip(1),
                component.Count,
                string.Join(" → ", walk.Concat(new[] { walk[0] }))));
        }
    }

    private static List<List<string>> StronglyConnected(Dictionary<string, List<string>> graph)
    {
        var index = new Dictionary<string, int>(System.StringComparer.Ordinal);
        var low = new Dictionary<string, int>(System.StringComparer.Ordinal);
        var onStack = new HashSet<string>(System.StringComparer.Ordinal);
        var stack = new Stack<string>();
        var result = new List<List<string>>();
        var counter = 0;

        void Visit(string node)
        {
            index[node] = low[node] = counter++;
            stack.Push(node);
            onStack.Add(node);
            foreach (var next in graph.TryGetValue(node, out var targets) ? targets : new List<string>())
            {
                if (!index.TryGetValue(next, out var seen))
                {
                    Visit(next);
                    low[node] = System.Math.Min(low[node], low[next]);
                }
                else if (onStack.Contains(next))
                {
                    low[node] = System.Math.Min(low[node], seen);
                }
            }

            if (low[node] != index[node])
            {
                return;
            }

            var component = new List<string>();
            string member;
            do
            {
                member = stack.Pop();
                onStack.Remove(member);
                component.Add(member);
            }
            while (member != node);

            if (component.Count > 1)
            {
                result.Add(component);
            }
        }

        foreach (var node in graph.Keys.OrderBy(k => k, System.StringComparer.Ordinal))
        {
            if (!index.ContainsKey(node))
            {
                Visit(node);
            }
        }

        return result.OrderBy(First, System.StringComparer.Ordinal).ToList();
    }

    private static List<string> ShortestCycle(Dictionary<string, List<string>> graph, string start, HashSet<string> members)
    {
        var previous = new Dictionary<string, string>(System.StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var next in graph[node].Where(members.Contains))
            {
                if (next == start)
                {
                    var path = new List<string> { node };
                    while (path[0] != start)
                    {
                        path.Insert(0, previous[path[0]]);
                    }

                    return path;
                }

                if (!previous.ContainsKey(next))
                {
                    previous[next] = node;
                    queue.Enqueue(next);
                }
            }
        }

        return new List<string> { start };
    }

    private static string First(List<string> component) => component.OrderBy(m => m, System.StringComparer.Ordinal).First();

    private static INamedTypeSymbol? TopLevel(ISymbol? symbol)
    {
        var type = symbol as INamedTypeSymbol ?? symbol?.ContainingType;
        while (type?.ContainingType is not null)
        {
            type = type.ContainingType;
        }

        return type?.OriginalDefinition;
    }

    private static string Name(INamedTypeSymbol type) => type.Name;

    private static string Namespace(INamedTypeSymbol type) =>
        type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : "<global>";
}
