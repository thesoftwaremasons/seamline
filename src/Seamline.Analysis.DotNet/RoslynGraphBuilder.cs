using System.Text.RegularExpressions;
using Seamline.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Seamline.Analysis.DotNet;

internal sealed partial class RoslynGraphBuilder
{
    public const string AdapterName = "dotnet-roslyn";
    public const string AdapterVersion = "0.1.0";

    private static readonly EvidenceProducer Producer = new(AdapterName, AdapterVersion);
    private static readonly HashSet<string> WriteOperations =
        ["Add", "AddAsync", "AddRange", "AddRangeAsync", "Update", "UpdateRange", "Remove", "RemoveRange", "Attach", "AttachRange", "ExecuteUpdate", "ExecuteUpdateAsync", "ExecuteDelete", "ExecuteDeleteAsync"];

    private static readonly HashSet<string> MissingReferenceCodes = ["CS0246", "CS0234", "CS0012", "CS0400", "CS0518"];
    private static readonly HashSet<string> ReflectionApis =
    [
        "System.Activator.CreateInstance",
        "System.Reflection.MethodBase.Invoke",
        "System.Reflection.ConstructorInfo.Invoke",
        "System.Reflection.MethodInfo.Invoke",
        "System.Type.InvokeMember",
        "System.Delegate.DynamicInvoke",
    ];

    private readonly LoadedWorkspace _workspace;
    private readonly ArchitectureGraph _graph = new();
    private readonly Dictionary<string, Node> _assemblies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _unresolvedByReason = new(StringComparer.Ordinal);
    private readonly List<FailedProject> _failed = [];
    private readonly HashSet<string> _inputFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Node> _tablesByProperty = new(StringComparer.Ordinal);
    private Node _workspaceNode = null!;
    private int _documents;
    private int _generatedDocuments;
    private int _compilationErrors;
    private int _referencesTotal;
    private int _referencesResolved;
    private int _referencesAmbiguous;
    private Confidence _cap;

    public RoslynGraphBuilder(LoadedWorkspace workspace) => _workspace = workspace;

    public ArchitectureGraph Graph => _graph;

    public IReadOnlyCollection<string> InputFiles => _inputFiles;

    public async Task BuildAsync(CancellationToken cancellationToken)
    {
        _workspaceNode = _graph.AddNode(NodeKind.Workspace, "workspace", Path.GetFileName(_workspace.Root));
        var entry = Relative(_workspace.EntryPath);
        var container = _workspace.EntryPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            ? _workspaceNode
            : _graph.AddNode(NodeKind.Solution, $"sln:{entry}", Path.GetFileNameWithoutExtension(entry), _workspaceNode.Id);
        _inputFiles.Add(_workspace.EntryPath);

        var projects = SelectProjects(_workspace.Solution);
        foreach (var project in projects)
        {
            var node = _graph.AddNode(NodeKind.Project, $"proj:{Relative(project.FilePath!)}", project.Name.Split('(')[0], container.Id, language: "csharp");
            if (ProjectFile.Read(project.FilePath!).IsTest)
            {
                node.Attributes["isTest"] = true;
            }

            var assembly = _graph.AddNode(NodeKind.Assembly, $"asm:{project.AssemblyName}", project.AssemblyName, node.Id);
            _assemblies[project.AssemblyName] = assembly;
            _inputFiles.Add(project.FilePath!);
        }

        foreach (var failure in _workspace.Failures.Where(f => projects.All(p => !SamePath(p.FilePath, f.ProjectPath))))
        {
            var key = $"proj:{Relative(failure.ProjectPath)}";
            var node = _graph.AddNode(NodeKind.Project, key, Path.GetFileNameWithoutExtension(failure.ProjectPath), container.Id, language: "csharp");
            node.Attributes["loaded"] = false;
            _failed.Add(new FailedProject(node.Id, failure.Message, 1));
        }

        foreach (var project in projects)
        {
            await DiscoverTablesAsync(project, cancellationToken).ConfigureAwait(false);
        }

        foreach (var project in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await AnalyzeProjectAsync(project, projects, cancellationToken).ConfigureAwait(false);
        }
    }

    public Coverage Coverage(string snapshotId)
    {
        var unresolved = _unresolvedByReason.Values.Sum();
        var limitations = new List<string>
        {
            "Interface and virtual calls are linked to the declared member only.",
            "Calls into framework and package assemblies are counted but not stored as edges.",
            "Dependency injection registrations and reflection targets are not resolved.",
        };
        if (_workspace.Mode == AnalysisMode.Safe)
        {
            limitations.Insert(0, "Safe mode: MSBuild was not evaluated, NuGet packages were referenced as metadata only, source generators did not run, and edges are capped at high confidence. Re-run with --trust for full analysis.");
            limitations.InsertRange(1, _workspace.Notes);
        }

        var projectCount = _graph.Nodes.Count(n => n.Kind == NodeKind.Project);
        return new Coverage(
            snapshotId,
            _workspace.Mode == AnalysisMode.Safe ? "safe" : "trusted",
            new ProjectCoverage(projectCount, projectCount - _failed.Count, [.. _failed.OrderBy(f => f.Project, StringComparer.Ordinal)]),
            new DocumentCoverage(_documents, _documents, _generatedDocuments),
            _compilationErrors,
            new ReferenceCoverage(
                _referencesTotal,
                _referencesResolved,
                _referencesAmbiguous,
                unresolved,
                new SortedDictionary<string, int>(_unresolvedByReason, StringComparer.Ordinal)),
            limitations);
    }

    private static List<Project> SelectProjects(Solution solution) =>
        [.. solution.Projects
            .Where(p => p.Language == LanguageNames.CSharp && p.FilePath is not null)
            .GroupBy(p => p.FilePath!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(p => TargetFrameworkVersion(p.Name)).First())
            .OrderBy(p => p.FilePath, StringComparer.Ordinal)];

    private static Version TargetFrameworkVersion(string projectName)
    {
        var match = TargetFrameworkPattern().Match(projectName);
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version) ? version : new Version(0, 0);
    }

    private async Task AnalyzeProjectAsync(Project project, List<Project> projects, CancellationToken cancellationToken)
    {
        var projectNode = _graph.FindByKey(NodeKind.Project, $"proj:{Relative(project.FilePath!)}")!;
        var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
        if (compilation is null)
        {
            _failed.Add(new FailedProject(projectNode.Id, "No compilation could be created.", 0));
            return;
        }

        var errors = compilation.GetDiagnostics(cancellationToken).Count(d => d.Severity == DiagnosticSeverity.Error);
        _compilationErrors += errors;
        projectNode.Attributes["compilationErrors"] = errors;
        _cap = _workspace.Mode == AnalysisMode.Safe || errors > 0 ? Confidence.High : Confidence.Certain;

        AddProjectReferences(project, projectNode, projects);

        foreach (var document in project.Documents.OrderBy(d => d.FilePath, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tree = await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
            if (tree is null || document.FilePath is null)
            {
                continue;
            }

            var isGenerated = IsGenerated(document.FilePath, tree, cancellationToken);
            _documents++;
            if (isGenerated)
            {
                _generatedDocuments++;
            }
            else
            {
                _inputFiles.Add(document.FilePath);
            }

            var model = compilation.GetSemanticModel(tree);
            new DocumentWalker(this, model, Relative(document.FilePath), cancellationToken).Walk(await tree.GetRootAsync(cancellationToken).ConfigureAwait(false));
        }
    }

    private async Task DiscoverTablesAsync(Project project, CancellationToken cancellationToken)
    {
        var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
        if (compilation is null)
        {
            return;
        }

        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = await tree.GetRootAsync(cancellationToken).ConfigureAwait(false);
            var model = compilation.GetSemanticModel(tree);
            foreach (var property in root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
            {
                if (DbSetEntity(property.Type) is not { } entityType
                    || model.GetDeclaredSymbol(property, cancellationToken) is not { } symbol
                    || PropertyKey(symbol) is not { } key)
                {
                    continue;
                }

                var entity = model.GetTypeInfo(entityType, cancellationToken).Type;
                var name = TableName(entity) ?? property.Identifier.ValueText;
                var table = _graph.AddNode(NodeKind.Table, $"table:{name}", name, _workspaceNode.Id);
                if (entity is not null && entity.TypeKind != TypeKind.Error)
                {
                    table.Attributes.TryAdd("entity", entity.ToDisplayString());
                }

                var location = Location(tree, property.Span);
                var evidence = new Evidence(StableId.ForEvidence("roslyn.semantic.dbset_declaration", location, table.Id), EvidenceCategory.CompilerResolved, "roslyn.semantic.dbset_declaration", Producer, location, table.Id);
                _graph.AddEvidence(evidence);
                table.Evidence.Add(evidence.Id);
                _tablesByProperty[key] = table;
            }
        }
    }

    private static TypeSyntax? DbSetEntity(TypeSyntax type) => type switch
    {
        NullableTypeSyntax nullable => DbSetEntity(nullable.ElementType),
        QualifiedNameSyntax qualified => DbSetEntity(qualified.Right),
        GenericNameSyntax { Identifier.ValueText: "DbSet", TypeArgumentList.Arguments: [var entity] } => entity,
        _ => null,
    };

    private static string? TableName(ITypeSymbol? entity) =>
        entity?.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.Name is "TableAttribute" or "Table")
            ?.ConstructorArguments.FirstOrDefault().Value as string;

    private static string? PropertyKey(IPropertySymbol property) =>
        property.OriginalDefinition.GetDocumentationCommentId() is { } id ? $"{property.ContainingAssembly?.Name}|{id}" : null;

    private void AddProjectReferences(Project project, Node projectNode, List<Project> projects)
    {
        var file = ProjectFile.Read(project.FilePath!);
        var relative = Relative(project.FilePath!);
        var method = _workspace.Mode == AnalysisMode.Trusted ? "msbuild.project_reference" : "xml.project_reference";

        foreach (var reference in project.ProjectReferences)
        {
            var target = projects.FirstOrDefault(p => p.Id == reference.ProjectId)
                ?? _workspace.Solution.GetProject(reference.ProjectId);
            if (target?.FilePath is null)
            {
                continue;
            }

            var targetNode = _graph.FindByKey(NodeKind.Project, $"proj:{Relative(target.FilePath)}");
            if (targetNode is null || targetNode == projectNode)
            {
                continue;
            }

            if (file.ProjectReferences.FirstOrDefault(r => SamePath(r.Include, target.FilePath)) is not { } declared)
            {
                continue;
            }

            var line = declared.Line;
            AddEdge(projectNode, EdgeKind.DependsOn, targetNode, method, EvidenceCategory.ConfigurationDerived, new SourceLocation(relative, line, 1, line, 1));
        }

        foreach (var package in file.PackageReferences.OrderBy(p => p.Include, StringComparer.Ordinal))
        {
            var packageNode = _graph.AddNode(NodeKind.ExternalDependency, $"nuget:{package.Include}", package.Include, _workspaceNode.Id, "nuget");
            if (package.Version is not null)
            {
                packageNode.Attributes.TryAdd("version", package.Version);
            }

            AddEdge(projectNode, EdgeKind.DependsOn, packageNode, "xml.package_reference", EvidenceCategory.ConfigurationDerived, new SourceLocation(relative, package.Line, 1, package.Line, 1));
        }
    }

    private Edge AddEdge(
        Node source,
        EdgeKind kind,
        Node target,
        string method,
        EvidenceCategory category,
        SourceLocation location,
        CallContext? context = null,
        IReadOnlyDictionary<string, object>? attributes = null,
        IReadOnlyDictionary<string, string>? detail = null)
    {
        var edgeId = StableId.ForEdge(source.Id, kind, target.Id);
        var evidence = new Evidence(StableId.ForEvidence(method, location, edgeId), category, method, Producer, location, edgeId, detail);
        return _graph.AddOccurrence(source.Id, kind, target.Id, evidence, context, attributes, _cap);
    }

    private void AddUnresolved(Node source, EdgeKind kind, string name, UnresolvedReason reason, SourceLocation location, CallContext? context, string method)
    {
        var target = _graph.AddNode(NodeKind.UnresolvedSymbol, $"unresolved:{name}", name, _workspaceNode.Id);
        var edge = AddEdge(source, kind, target, method, EvidenceCategory.HeuristicallyInferred, location, context);
        edge.Resolution = Resolution.Unresolved;
        edge.UnresolvedReason = reason;
        var key = WireName.Of(reason);
        _unresolvedByReason[key] = _unresolvedByReason.GetValueOrDefault(key) + 1;
    }

    private Node? NodeFor(ISymbol? symbol)
    {
        switch (symbol)
        {
            case null:
                return null;
            case IMethodSymbol { MethodKind: MethodKind.LambdaMethod or MethodKind.LocalFunction or MethodKind.AnonymousFunction } local:
                return NodeFor(local.ContainingSymbol);
            case IMethodSymbol method:
                return MethodNode(Canonical(method));
            case INamedTypeSymbol type:
                return TypeNode(type.OriginalDefinition);
            case IPropertySymbol or IFieldSymbol or IEventSymbol:
                return NodeFor(symbol.ContainingType);
            default:
                return null;
        }
    }

    private static IMethodSymbol Canonical(IMethodSymbol method)
    {
        var original = (method.ReducedFrom ?? method).OriginalDefinition;
        return original.PartialDefinitionPart ?? original;
    }

    private Node? AssemblyOf(ISymbol symbol) =>
        symbol.ContainingAssembly is { } assembly ? _assemblies.GetValueOrDefault(assembly.Name) : null;

    private Node? TypeNode(INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Error || AssemblyOf(type) is not { } assembly || type.GetDocumentationCommentId() is not { } docId)
        {
            return null;
        }

        var key = $"{assembly.Name}|{docId}";
        var kind = type.TypeKind == TypeKind.Interface ? NodeKind.Interface : NodeKind.Class;
        if (_graph.FindByKey(kind, key) is { } existing)
        {
            return existing;
        }

        var parent = type.ContainingType is { } containing ? TypeNode(containing) : NamespaceNode(assembly, type.ContainingNamespace);
        var node = _graph.AddNode(kind, key, type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), parent?.Id, Subkind(type), "csharp");
        node.Attributes["accessibility"] = WireName.Of(type.DeclaredAccessibility);
        if (type.IsAbstract && type.TypeKind != TypeKind.Interface)
        {
            node.Attributes["isAbstract"] = true;
        }

        if (type.IsStatic)
        {
            node.Attributes["isStatic"] = true;
        }

        Declare(node, type);
        return node;
    }

    private Node? MethodNode(IMethodSymbol method)
    {
        if (AssemblyOf(method) is not { } assembly || method.GetDocumentationCommentId() is not { } docId || TypeNode(method.ContainingType.OriginalDefinition) is not { } parent)
        {
            return null;
        }

        var key = $"{assembly.Name}|{docId}";
        if (_graph.FindByKey(NodeKind.Method, key) is { } existing)
        {
            return existing;
        }

        var name = method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor ? method.ContainingType.Name : method.Name;
        var node = _graph.AddNode(NodeKind.Method, key, $"{method.ContainingType.Name}.{name}", parent.Id, Subkind(method), "csharp");
        node.Attributes["accessibility"] = WireName.Of(method.DeclaredAccessibility);
        if (method.IsAsync)
        {
            node.Attributes["isAsync"] = true;
        }

        if (method.IsStatic)
        {
            node.Attributes["isStatic"] = true;
        }

        if (method.IsStatic && method.Name is "Main" or "<Main>$")
        {
            node.Attributes["isCompositionRoot"] = true;
        }

        Declare(node, method);
        return node;
    }

    private Node? EndpointNode(IMethodSymbol host, string verb, string route, SourceLocation location)
    {
        if (MethodNode(Canonical(host)) is not { } owner)
        {
            return null;
        }

        var key = $"{owner.Key}|endpoint:{verb} {route}";
        if (_graph.FindByKey(NodeKind.Method, key) is { } existing)
        {
            return existing;
        }

        var node = _graph.AddNode(NodeKind.Method, key, $"{verb} {route}", owner.ParentId, "method", "csharp");
        node.Attributes["endpoint"] = true;
        node.Attributes["httpMethod"] = verb;
        node.Attributes["route"] = route;
        node.Locations.Add(location);
        return node;
    }

    private Node NamespaceNode(Node assembly, INamespaceSymbol? ns)
    {
        var name = ns is null || ns.IsGlobalNamespace ? "<global>" : ns.ToDisplayString();
        var node = _graph.AddNode(NodeKind.Namespace, $"ns:{assembly.Name}:{name}", name, assembly.Id);
        node.Attributes.TryAdd("namespaceGroup", name);
        return node;
    }

    private void Declare(Node node, ISymbol symbol)
    {
        var references = symbol.DeclaringSyntaxReferences.Length > 0
            ? symbol.DeclaringSyntaxReferences.Select(r => (r.SyntaxTree, r.Span)).ToList()
            : symbol.ContainingType?.DeclaringSyntaxReferences.Select(r => (r.SyntaxTree, r.Span)).Take(1).ToList() ?? [];

        foreach (var (tree, span) in references.Where(r => r.SyntaxTree.FilePath is { Length: > 0 }))
        {
            var location = Location(tree, span);
            if (!node.Locations.Contains(location))
            {
                node.Locations.Add(location);
                node.Locations.Sort((a, b) => string.CompareOrdinal(a.ToString(), b.ToString()));
            }

            var evidence = new Evidence(StableId.ForEvidence("roslyn.semantic.declaration", location, node.Id), EvidenceCategory.CompilerResolved, "roslyn.semantic.declaration", Producer, location, node.Id);
            _graph.AddEvidence(evidence);
            node.Evidence.Add(evidence.Id);

        }

        var generated = references.Where(r => r.SyntaxTree.FilePath is { Length: > 0 }).Select(r => IsGenerated(r.SyntaxTree.FilePath, r.SyntaxTree, CancellationToken.None)).ToList();
        if (generated.Count > 0 && generated.TrueForAll(g => g))
        {
            node.Attributes["isGenerated"] = true;
        }

        if (symbol.IsImplicitlyDeclared)
        {
            node.Attributes["isImplicit"] = true;
        }
    }

    private SourceLocation Location(SyntaxTree tree, Microsoft.CodeAnalysis.Text.TextSpan span)
    {
        var lines = tree.GetLineSpan(span);
        return new SourceLocation(Relative(tree.FilePath), lines.StartLinePosition.Line + 1, lines.StartLinePosition.Character + 1, lines.EndLinePosition.Line + 1, lines.EndLinePosition.Character + 1);
    }

    private static string Subkind(INamedTypeSymbol type) => type switch
    {
        { IsRecord: true, TypeKind: TypeKind.Struct } => "record_struct",
        { IsRecord: true } => "record",
        { TypeKind: TypeKind.Struct } => "struct",
        { TypeKind: TypeKind.Enum } => "enum",
        { TypeKind: TypeKind.Delegate } => "delegate",
        { TypeKind: TypeKind.Interface } => "interface",
        _ => "class",
    };

    private static string Subkind(IMethodSymbol method) => method.MethodKind switch
    {
        MethodKind.Constructor or MethodKind.StaticConstructor => "constructor",
        MethodKind.PropertyGet => "property_get",
        MethodKind.PropertySet => "property_set",
        MethodKind.EventAdd => "event_add",
        MethodKind.EventRemove => "event_remove",
        MethodKind.UserDefinedOperator or MethodKind.Conversion => "operator",
        _ => "method",
    };

    private static bool IsGenerated(string path, SyntaxTree tree, CancellationToken cancellationToken)
    {
        var normalized = path.Replace('\\', '/');
        if (normalized.Contains("/obj/", StringComparison.Ordinal) || normalized.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) || normalized.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var leading = tree.GetRoot(cancellationToken).GetLeadingTrivia().ToFullString();
        return leading.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase);
    }

    private string Relative(string path) => PathUtil.Relative(_workspace.Root, path);

    private static bool SamePath(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\(net(\d+\.\d+)")]
    private static partial Regex TargetFrameworkPattern();

    private sealed partial class DocumentWalker
    {
        private readonly RoslynGraphBuilder _owner;
        private readonly SemanticModel _model;
        private readonly bool _treeHasMissingReference;
        private readonly CancellationToken _cancellationToken;
        private readonly CallContextAnalyzer _context;
        private readonly Dictionary<int, string> _diagnosticCodes = [];

        public DocumentWalker(RoslynGraphBuilder owner, SemanticModel model, string file, CancellationToken cancellationToken)
        {
            _owner = owner;
            _model = model;
            _cancellationToken = cancellationToken;
            _context = new CallContextAnalyzer(model, file);
            foreach (var diagnostic in model.GetDiagnostics(cancellationToken: cancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                _diagnosticCodes.TryAdd(diagnostic.Location.SourceSpan.Start, diagnostic.Id);
            }

            _treeHasMissingReference = _diagnosticCodes.Values.Any(MissingReferenceCodes.Contains)
                || model.Compilation.GetDiagnostics(cancellationToken).Any(d => d.Id == "CS0006" || d.Id == "CS0009");
        }

        public void Walk(SyntaxNode root)
        {
            foreach (var node in root.DescendantNodes())
            {
                _cancellationToken.ThrowIfCancellationRequested();
                switch (node)
                {
                    case BaseTypeDeclarationSyntax or DelegateDeclarationSyntax:
                        DeclareType(node);
                        break;
                    case BaseMethodDeclarationSyntax or AccessorDeclarationSyntax:
                        _owner.NodeFor(_model.GetDeclaredSymbol(node, _cancellationToken));
                        break;
                    case PropertyDeclarationSyntax { ExpressionBody: not null } property:
                        _owner.NodeFor(_model.GetDeclaredSymbol(property, _cancellationToken)?.GetMethod);
                        break;
                    case InvocationExpressionSyntax invocation:
                        Invocation(invocation);
                        break;
                    case BaseObjectCreationExpressionSyntax creation:
                        Creation(creation);
                        break;
                    case SimpleNameSyntax name:
                        Name(name);
                        break;
                }
            }
        }

        private void DeclareType(SyntaxNode declaration)
        {
            if (_model.GetDeclaredSymbol(declaration, _cancellationToken) is not INamedTypeSymbol type || _owner.TypeNode(type) is not { } node)
            {
                return;
            }

            if (declaration is not BaseTypeDeclarationSyntax { BaseList: { } baseList })
            {
                return;
            }

            foreach (var baseType in baseList.Types)
            {
                if (_model.GetTypeInfo(baseType.Type, _cancellationToken).Type is not INamedTypeSymbol target || _owner.TypeNode(target.OriginalDefinition) is not { } targetNode)
                {
                    continue;
                }

                var kind = target.TypeKind == TypeKind.Interface && type.TypeKind != TypeKind.Interface ? EdgeKind.Implements : EdgeKind.Inherits;
                _owner.AddEdge(node, kind, targetNode, "roslyn.semantic.base_type", EvidenceCategory.CompilerResolved, Location(baseType));
            }
        }

        private void Invocation(InvocationExpressionSyntax invocation)
        {
            if (Source(invocation) is not { } source || IsNameOf(invocation))
            {
                return;
            }

            _owner._referencesTotal++;
            var info = _model.GetSymbolInfo(invocation, _cancellationToken);
            var context = _context.For(invocation);
            var location = CallSite(invocation);

            if (info.Symbol is IMethodSymbol method)
            {
                _owner._referencesResolved++;
                if (method.MethodKind == MethodKind.DelegateInvoke)
                {
                    _owner._referencesResolved--;
                    _owner.AddUnresolved(source, EdgeKind.Calls, $"delegate:{method.ContainingType.ToDisplayString()}", UnresolvedReason.DelegateTargetUnknown, location, context, "roslyn.semantic.invocation");
                    return;
                }

                var apiName = $"{method.ContainingType.ToDisplayString()}.{method.Name}";
                if (ReflectionApis.Contains(apiName))
                {
                    _owner._referencesResolved--;
                    _owner.AddUnresolved(source, EdgeKind.Calls, $"reflection:{apiName}", UnresolvedReason.Reflection, location, context, "roslyn.detect.reflection");
                    return;
                }

                if (_owner.NodeFor(method) is { } target)
                {
                    _owner.AddEdge(source, EdgeKind.Calls, target, "roslyn.semantic.invocation", EvidenceCategory.CompilerResolved, location, context, CallAttributes(invocation, method));
                }

                return;
            }

            if (_model.GetTypeInfo(invocation, _cancellationToken).Type?.TypeKind == TypeKind.Dynamic || IsDynamicReceiver(invocation))
            {
                _owner.AddUnresolved(source, EdgeKind.Calls, $"dynamic:{InvokedText(invocation)}", UnresolvedReason.DynamicDispatch, location, context, "roslyn.syntax.unbound_invocation");
                return;
            }

            if (info.CandidateSymbols.Length > 0)
            {
                _owner._referencesAmbiguous++;
                _owner.AddUnresolved(source, EdgeKind.Calls, InvokedText(invocation), UnresolvedReason.AmbiguousOverload, location, context, "roslyn.syntax.unbound_invocation");
                return;
            }

            _owner.AddUnresolved(source, EdgeKind.Calls, InvokedText(invocation), ReasonAt(invocation), location, context, "roslyn.syntax.unbound_invocation");
        }

        private void Creation(BaseObjectCreationExpressionSyntax creation)
        {
            if (Source(creation) is not { } source)
            {
                return;
            }

            _owner._referencesTotal++;
            var location = Location(creation);
            if (_model.GetSymbolInfo(creation, _cancellationToken).Symbol is IMethodSymbol constructor)
            {
                _owner._referencesResolved++;
                if (_owner.NodeFor(constructor) is { } target)
                {
                    var attributes = new SortedDictionary<string, object>(StringComparer.Ordinal) { ["dispatch"] = "static" };
                    _owner.AddEdge(source, EdgeKind.Calls, target, "roslyn.semantic.object_creation", EvidenceCategory.CompilerResolved, location, _context.For(creation), attributes);
                }

                return;
            }

            var name = creation is ObjectCreationExpressionSyntax explicitCreation ? explicitCreation.Type.ToString() : "new()";
            _owner.AddUnresolved(source, EdgeKind.Calls, $"new {name}", ReasonAt(creation), location, null, "roslyn.syntax.unbound_invocation");
        }

        private void Name(SimpleNameSyntax name)
        {
            if (name.Parent is QualifiedNameSyntax q && q.Left == name || IsDeclarationContext(name))
            {
                return;
            }

            var symbol = _model.GetSymbolInfo(name, _cancellationToken).Symbol;
            switch (symbol)
            {
                case INamedTypeSymbol type when !IsInsideBaseList(name):
                    TypeReference(name, type);
                    break;
                case IPropertySymbol property:
                    PropertyAccess(name, property);
                    break;
                case null when _diagnosticCodes.TryGetValue(name.SpanStart, out var code) && MissingReferenceCodes.Contains(code) && Source(name) is { } source:
                    _owner._referencesTotal++;
                    _owner.AddUnresolved(source, EdgeKind.References, name.Identifier.ValueText, UnresolvedReason.MissingReference, Location(name), null, "roslyn.syntax.unbound_invocation");
                    break;
            }
        }

        private void TypeReference(SimpleNameSyntax name, INamedTypeSymbol type)
        {
            if (Source(name) is not { } source || _owner.TypeNode(type.OriginalDefinition) is not { } target || source == target)
            {
                return;
            }

            if (_owner.NodeFor(type.OriginalDefinition) is null)
            {
                return;
            }

            var attributes = new SortedDictionary<string, object>(StringComparer.Ordinal) { ["role"] = Role(name) };
            _owner.AddEdge(source, EdgeKind.References, target, "roslyn.semantic.type_reference", EvidenceCategory.CompilerResolved, Location(name), null, attributes);
        }

        private void PropertyAccess(SimpleNameSyntax name, IPropertySymbol property)
        {
            if (Source(name) is not { } source)
            {
                return;
            }

            var expression = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? (SyntaxNode)access : name;
            if (PropertyKey(property) is { } key && _owner._tablesByProperty.TryGetValue(key, out var table))
            {
                var operation = expression.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } call && call.Expression == expression
                    ? call.Name.Identifier.ValueText
                    : null;
                var kind = operation is not null && WriteOperations.Contains(operation) ? EdgeKind.Writes : EdgeKind.Reads;
                var via = new SortedDictionary<string, object>(StringComparer.Ordinal) { ["via"] = "ef_core_dbset" };
                _owner.AddEdge(source, kind, table, "roslyn.semantic.dbset_access", EvidenceCategory.CompilerResolved, Location(name), _context.For(name), via);
                return;
            }

            var isWrite = expression.Parent is AssignmentExpressionSyntax assignment && assignment.Left == expression;
            var accessor = isWrite ? property.OriginalDefinition.SetMethod : property.OriginalDefinition.GetMethod;
            if (accessor is null || _owner.NodeFor(accessor) is not { } target || target == source)
            {
                return;
            }

            var attributes = new SortedDictionary<string, object>(StringComparer.Ordinal) { ["dispatch"] = Dispatch(accessor) };
            _owner.AddEdge(source, EdgeKind.Calls, target, "roslyn.semantic.invocation", EvidenceCategory.CompilerResolved, Location(name), _context.For(name), attributes);
        }

        private Node? Source(SyntaxNode node)
        {
            var symbol = _model.GetEnclosingSymbol(node.SpanStart, _cancellationToken);
            while (symbol is not null)
            {
                switch (symbol)
                {
                    case IMethodSymbol { MethodKind: MethodKind.LambdaMethod or MethodKind.AnonymousFunction } lambda when Endpoint(lambda) is { } endpoint:
                        return endpoint;
                    case IMethodSymbol { MethodKind: not (MethodKind.LambdaMethod or MethodKind.LocalFunction or MethodKind.AnonymousFunction) } method:
                        return _owner.NodeFor(method);
                    case INamedTypeSymbol type:
                        return _owner.NodeFor(type);
                }

                symbol = symbol.ContainingSymbol;
            }

            return null;
        }

        private Node? Endpoint(IMethodSymbol lambda)
        {
            if (lambda.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken) is not AnonymousFunctionExpressionSyntax syntax
                || syntax.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } arguments }
                || CallContextAnalyzer.InvokedName(invocation) is not { } name
                || HttpVerb(name) is not { } verb
                || arguments.Arguments.Count < 2)
            {
                return null;
            }

            var host = lambda.ContainingSymbol;
            while (host is IMethodSymbol { MethodKind: MethodKind.LambdaMethod or MethodKind.LocalFunction or MethodKind.AnonymousFunction })
            {
                host = host.ContainingSymbol;
            }

            if (host is not IMethodSymbol hostMethod)
            {
                return null;
            }

            var routeExpression = arguments.Arguments[0].Expression;
            var route = _model.GetConstantValue(routeExpression, _cancellationToken) is { HasValue: true, Value: string text } ? text : routeExpression.ToString();
            return _owner.EndpointNode(hostMethod, verb, route, Location(invocation));
        }

        private static string? HttpVerb(string name) => name switch
        {
            "MapGet" => "GET",
            "MapPost" => "POST",
            "MapPut" => "PUT",
            "MapDelete" => "DELETE",
            "MapPatch" => "PATCH",
            "MapMethods" or "Map" => "ANY",
            "MapFallback" => "FALLBACK",
            _ => null,
        };

        private static SortedDictionary<string, object> CallAttributes(InvocationExpressionSyntax invocation, IMethodSymbol method)
        {
            var attributes = new SortedDictionary<string, object>(StringComparer.Ordinal) { ["dispatch"] = Dispatch(method) };
            if (invocation.Parent is AwaitExpressionSyntax || IsAwaitable(method.ReturnType))
            {
                attributes["isAsync"] = true;
            }

            return attributes;
        }

        private static string Dispatch(IMethodSymbol method) => method switch
        {
            { ReducedFrom: not null } or { IsStatic: true } => "static",
            { ContainingType.TypeKind: TypeKind.Interface } => "interface",
            { IsVirtual: true } or { IsAbstract: true } or { IsOverride: true } => "virtual",
            _ => "static",
        };

        private static bool IsAwaitable(ITypeSymbol type) =>
            type.Name is "Task" or "ValueTask" && type.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks";

        private bool IsDynamicReceiver(InvocationExpressionSyntax invocation) =>
            invocation.Expression is MemberAccessExpressionSyntax access
            && _model.GetTypeInfo(access.Expression, _cancellationToken).Type?.TypeKind == TypeKind.Dynamic;

        private UnresolvedReason ReasonAt(SyntaxNode node)
        {
            return _treeHasMissingReference || _diagnosticCodes.Any(d => node.Span.Contains(d.Key) && MissingReferenceCodes.Contains(d.Value))
                ? UnresolvedReason.MissingReference
                : UnresolvedReason.CompilationError;
        }

        private bool IsNameOf(InvocationExpressionSyntax invocation) =>
            invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }
            && _model.GetConstantValue(invocation, _cancellationToken).HasValue;

        private static string InvokedText(InvocationExpressionSyntax invocation)
        {
            var text = WhitespacePattern().Replace(invocation.Expression.ToString(), string.Empty);
            return text.Length > 120 ? text[..120] : text;
        }

        private static bool IsDeclarationContext(SyntaxNode name) =>
            name.Ancestors().Any(a => a is UsingDirectiveSyntax or ExternAliasDirectiveSyntax
                || (a is BaseNamespaceDeclarationSyntax ns && ns.Name.Span.Contains(name.Span)));

        private static bool IsInsideBaseList(SyntaxNode name) => name.Ancestors().Any(a => a is BaseListSyntax);

        private static string Role(SyntaxNode name)
        {
            foreach (var ancestor in name.Ancestors())
            {
                switch (ancestor)
                {
                    case TypeArgumentListSyntax:
                        return "generic_argument";
                    case AttributeSyntax:
                        return "attribute";
                    case CastExpressionSyntax:
                        return "cast";
                    case TypeOfExpressionSyntax:
                        return "typeof";
                    case ParameterSyntax:
                        return "parameter";
                    case MethodDeclarationSyntax m when m.ReturnType.Span.Contains(name.Span):
                        return "return";
                    case FieldDeclarationSyntax or PropertyDeclarationSyntax or EventFieldDeclarationSyntax:
                        return "field";
                    case LocalDeclarationStatementSyntax or DeclarationExpressionSyntax or ForEachStatementSyntax:
                        return "local";
                    case StatementSyntax or MemberDeclarationSyntax:
                        return "other";
                }
            }

            return "other";
        }

        private SourceLocation Location(SyntaxNode node) => _owner.Location(node.SyntaxTree, node.Span);

        private SourceLocation CallSite(InvocationExpressionSyntax invocation)
        {
            var start = invocation.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.SpanStart,
                MemberBindingExpressionSyntax binding => binding.Name.SpanStart,
                _ => invocation.SpanStart,
            };
            return _owner.Location(invocation.SyntaxTree, Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(start, invocation.Span.End));
        }

        [GeneratedRegex(@"\s+")]
        private static partial Regex WhitespacePattern();
    }
}
