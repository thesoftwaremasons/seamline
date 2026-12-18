using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Seamline.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class QueryInLoopAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> WriteOperations = new HashSet<string>
    {
        "Add", "AddAsync", "AddRange", "AddRangeAsync", "Update", "UpdateRange", "Remove", "RemoveRange", "Attach", "AttachRange",
        "ExecuteUpdate", "ExecuteUpdateAsync", "ExecuteDelete", "ExecuteDeleteAsync",
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rules.QueryInLoop);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeProperty, OperationKind.PropertyReference);
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
    }

    private static void AnalyzeProperty(OperationAnalysisContext context)
    {
        var reference = (IPropertyReferenceOperation)context.Operation;
        if (EntityOf(reference.Property.Type) is { } entity)
        {
            Report(context, reference, TableName(entity) ?? reference.Property.Name);
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod.Name == "Set" && invocation.TargetMethod.IsGenericMethod && EntityOf(invocation.Type) is { } entity)
        {
            Report(context, invocation, TableName(entity) ?? entity.Name);
        }
    }

    private static void Report(OperationAnalysisContext context, IOperation access, string table)
    {
        var loops = Loops.Around(access.Syntax, access.SemanticModel!);
        if (loops.Count == 0)
        {
            return;
        }

        var writes = access.Parent is IInvocationOperation call && call.Instance == access && WriteOperations.Contains(call.TargetMethod.Name);
        var method = context.ContainingSymbol is IMethodSymbol m && m.AssociatedSymbol is null ? m.ContainingType.Name + "." + m.Name : context.ContainingSymbol.ContainingType?.Name + "." + context.ContainingSymbol.Name;
        context.ReportDiagnostic(Diagnostic.Create(
            Rules.QueryInLoop,
            access.Syntax.GetLocation(),
            method,
            writes ? "writes" : "reads",
            table,
            string.Join(", ", loops.Distinct())));
    }

    private static ITypeSymbol? EntityOf(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "DbSet", Arity: 1 } set ? set.TypeArguments[0] : null;

    private static string? TableName(ITypeSymbol entity) =>
        entity.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.Name == "TableAttribute" || a.AttributeClass?.Name == "Table")
            ?.ConstructorArguments.FirstOrDefault().Value as string;
}
