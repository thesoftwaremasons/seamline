using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Seamline.Analyzers;

internal static class Loops
{
    private static readonly HashSet<string> IteratingTypes = new HashSet<string>
    {
        "System.Linq.Enumerable",
        "System.Linq.ParallelEnumerable",
        "System.Threading.Tasks.Parallel",
    };

    public static IReadOnlyList<string> Around(SyntaxNode node, SemanticModel model)
    {
        var kinds = new List<string>();
        var child = node;
        foreach (var ancestor in node.Ancestors())
        {
            var kind = Kind(ancestor, child, model);
            if (kind != null)
            {
                kinds.Add(kind);
            }

            if (ancestor is BaseMethodDeclarationSyntax || ancestor is AccessorDeclarationSyntax || ancestor is LocalFunctionStatementSyntax
                || ancestor is CompilationUnitSyntax || ancestor is PropertyDeclarationSyntax || ancestor is FieldDeclarationSyntax)
            {
                break;
            }

            child = ancestor;
        }

        kinds.Reverse();
        return kinds;
    }

    private static string? Kind(SyntaxNode ancestor, SyntaxNode child, SemanticModel model)
    {
        switch (ancestor)
        {
            case CommonForEachStatementSyntax f when child == f.Statement:
                return "foreach";
            case ForStatementSyntax f when child != f.Declaration && !(child is ExpressionSyntax e && f.Initializers.Contains(e)):
                return "for";
            case WhileStatementSyntax w when !IsPolling(w.Condition):
                return "while";
            case DoStatementSyntax d when !IsPolling(d.Condition):
                return "do";
            case AnonymousFunctionExpressionSyntax lambda:
                return IteratingCall(lambda, model);
            default:
                return null;
        }
    }

    private static bool IsPolling(ExpressionSyntax condition) =>
        condition.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(n => n.Identifier.ValueText == "IsCancellationRequested" || n.Identifier.ValueText == "WaitForNextTickAsync");

    private static string? IteratingCall(AnonymousFunctionExpressionSyntax lambda, SemanticModel model)
    {
        if (!(lambda.Parent is ArgumentSyntax argument) || !(argument.Parent?.Parent is InvocationExpressionSyntax invocation))
        {
            return null;
        }

        if (!(model.GetSymbolInfo(invocation).Symbol is IMethodSymbol method))
        {
            return null;
        }

        var original = method.ReducedFrom ?? method;
        var type = original.ContainingType.ToDisplayString();
        if (IteratingTypes.Contains(type))
        {
            return type.EndsWith("Parallel", System.StringComparison.Ordinal) ? "parallel" : "linq";
        }

        return original.Name == "ForEach" ? "foreach_method" : null;
    }
}
