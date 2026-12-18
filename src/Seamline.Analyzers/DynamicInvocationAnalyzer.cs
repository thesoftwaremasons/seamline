using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Seamline.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DynamicInvocationAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> ReflectionApis = new HashSet<string>
    {
        "System.Activator.CreateInstance",
        "System.Reflection.MethodBase.Invoke",
        "System.Reflection.ConstructorInfo.Invoke",
        "System.Reflection.MethodInfo.Invoke",
        "System.Type.InvokeMember",
        "System.Delegate.DynamicInvoke",
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rules.DynamicInvocation);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeDynamic, OperationKind.DynamicInvocation);
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
    }

    private static void AnalyzeDynamic(OperationAnalysisContext context)
    {
        var invocation = (IDynamicInvocationOperation)context.Operation;
        var target = invocation.Operation is IDynamicMemberReferenceOperation member ? member.MemberName : invocation.Operation.Syntax.ToString();
        Report(context, target, "dynamic dispatch");
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        var name = method.ContainingType.ToDisplayString() + "." + method.Name;
        if (ReflectionApis.Contains(name))
        {
            Report(context, method.ContainingType.Name + "." + method.Name, "reflection");
        }
    }

    private static void Report(OperationAnalysisContext context, string target, string how)
    {
        var source = context.ContainingSymbol.ContainingType?.Name + "." + context.ContainingSymbol.Name;
        context.ReportDiagnostic(Diagnostic.Create(Rules.DynamicInvocation, context.Operation.Syntax.GetLocation(), source, target, how));
    }
}
