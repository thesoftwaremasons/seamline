using Seamline.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Seamline.Analysis.DotNet;

internal sealed class CallContextAnalyzer
{
    private static readonly HashSet<string> IteratingTypes = ["System.Linq.Enumerable", "System.Linq.ParallelEnumerable", "System.Threading.Tasks.Parallel"];

    private readonly SemanticModel _model;
    private readonly string _file;
    private readonly Dictionary<SyntaxNode, IReadOnlyList<(TextSpan Region, string Id)>> _transactions = [];

    public CallContextAnalyzer(SemanticModel model, string relativeFile)
    {
        _model = model;
        _file = relativeFile;
    }

    public CallContext For(SyntaxNode node)
    {
        var kinds = new List<string>();
        SyntaxNode? body = null;
        var child = node;
        foreach (var ancestor in node.Ancestors())
        {
            var kind = LoopKind(ancestor, child);
            if (kind is not null)
            {
                kinds.Add(kind);
            }

            if (IsBody(ancestor))
            {
                body = ancestor;
                break;
            }

            child = ancestor;
        }

        kinds.Reverse();
        var scope = body is null ? null : TransactionsIn(body).FirstOrDefault(t => t.Region.Contains(node.SpanStart) && !IsTransactionBoundary(node)).Id;
        return new CallContext(kinds.Count, kinds, scope);
    }

    public static string? InvokedName(SyntaxNode node) => node switch
    {
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax m } => m.Name.Identifier.ValueText,
        InvocationExpressionSyntax { Expression: SimpleNameSyntax s } => s.Identifier.ValueText,
        InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax b } => b.Name.Identifier.ValueText,
        _ => null,
    };

    private static bool IsBody(SyntaxNode node) =>
        node is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or LocalFunctionStatementSyntax or CompilationUnitSyntax
            or PropertyDeclarationSyntax or FieldDeclarationSyntax;

    private string? LoopKind(SyntaxNode ancestor, SyntaxNode child) => ancestor switch
    {
        CommonForEachStatementSyntax f when child == f.Statement => "foreach",
        ForStatementSyntax f when child != f.Declaration && !(child is ExpressionSyntax e && f.Initializers.Contains(e)) => "for",
        WhileStatementSyntax w when !IsPolling(w.Condition) => "while",
        DoStatementSyntax d when !IsPolling(d.Condition) => "do",
        AnonymousFunctionExpressionSyntax lambda when IteratingCall(lambda) is { } name => name,
        _ => null,
    };

    private static bool IsPolling(ExpressionSyntax condition) =>
        condition.DescendantNodesAndSelf().Any(n => n is SimpleNameSyntax { Identifier.ValueText: "IsCancellationRequested" or "WaitForNextTickAsync" });

    private string? IteratingCall(AnonymousFunctionExpressionSyntax lambda)
    {
        if (lambda.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } })
        {
            return null;
        }

        if (_model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
        {
            return null;
        }

        var original = method.ReducedFrom ?? method;
        var type = original.ContainingType.ToDisplayString();
        if (IteratingTypes.Contains(type))
        {
            return type.EndsWith("Parallel", StringComparison.Ordinal) ? "parallel" : "linq";
        }

        return original.Name == "ForEach" ? "foreach_method" : null;
    }

    private static bool IsTransactionBoundary(SyntaxNode node)
    {
        var name = InvokedName(node);
        return name is not null && (IsTransactionStart(name) || IsTransactionEnd(name));
    }

    private static bool IsTransactionStart(string name) => name.StartsWith("BeginTransaction", StringComparison.Ordinal);

    private static bool IsTransactionEnd(string name) =>
        name.StartsWith("Commit", StringComparison.Ordinal) || name is "Complete" or "Rollback" or "RollbackAsync";

    private IReadOnlyList<(TextSpan Region, string Id)> TransactionsIn(SyntaxNode body)
    {
        if (_transactions.TryGetValue(body, out var cached))
        {
            return cached;
        }

        var regions = new List<(TextSpan, string)>();
        var invocations = body.DescendantNodes().OfType<InvocationExpressionSyntax>().ToList();
        var starts = body.DescendantNodes().Where(n =>
            (n is InvocationExpressionSyntax && InvokedName(n) is { } name && IsTransactionStart(name))
            || (n is ObjectCreationExpressionSyntax creation && creation.Type.ToString().EndsWith("TransactionScope", StringComparison.Ordinal)));

        foreach (var start in starts)
        {
            var end = invocations.FirstOrDefault(i => i.SpanStart > start.Span.End && IsTransactionEnd(InvokedName(i) ?? string.Empty))?.Span.End
                ?? start.Ancestors().OfType<BlockSyntax>().FirstOrDefault()?.Span.End
                ?? body.Span.End;
            var line = start.GetLocation().GetLineSpan().StartLinePosition;
            var id = StableId.Hash("t_", _file, line.Line.ToString(System.Globalization.CultureInfo.InvariantCulture), line.Character.ToString(System.Globalization.CultureInfo.InvariantCulture));
            regions.Add((TextSpan.FromBounds(start.Span.End, end), id));
        }

        _transactions[body] = regions;
        return regions;
    }
}
