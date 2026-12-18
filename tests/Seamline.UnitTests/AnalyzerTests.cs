using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Seamline.Analyzers;

namespace Seamline.UnitTests;

public class AnalyzerTests
{
    private const string EntityFramework = """
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContext { public DbSet<T> Set<T>() where T : class => new(); }
            public class DbSet<T> : System.Linq.IQueryable<T> where T : class
            {
                public void Add(T entity) { }
                public System.Type ElementType => typeof(T);
                public System.Linq.Expressions.Expression Expression => null!;
                public System.Linq.IQueryProvider Provider => null!;
                public System.Collections.Generic.IEnumerator<T> GetEnumerator() => null!;
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => null!;
            }
        }
        """;

    [Fact]
    public async Task Namespace_and_type_cycles_are_reported_with_a_path()
    {
        var diagnostics = await AnalyzeAsync("""
            namespace Shop.Orders { public class Order { public Shop.Billing.Invoice? Invoice; } }
            namespace Shop.Billing { public class Invoice { public Shop.Orders.Order? Order; } }
            namespace Shop.Catalog { public class Product { public Shop.Orders.Order? LastOrder; } }
            """);

        var ns = Assert.Single(diagnostics, d => d.Id == "SLCYCLE001");
        Assert.Equal("Namespace dependency cycle (2 members): Shop.Billing → Shop.Orders → Shop.Billing", ns.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Single(ns.AdditionalLocations);
        var type = Assert.Single(diagnostics, d => d.Id == "SLCYCLE002");
        Assert.Equal("Type dependency cycle (2 members): Invoice → Order → Invoice", type.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Nested_types_and_one_way_dependencies_are_not_cycles()
    {
        var diagnostics = await AnalyzeAsync("""
            namespace Shop
            {
                public class Outer { public Inner? Child; public class Inner { public Outer? Parent; } }
                public class User { public Outer? Uses; }
            }
            """);

        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("SLCYCLE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Database_access_inside_loops_is_reported()
    {
        var diagnostics = await AnalyzeAsync(EntityFramework, """
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading;
            using Microsoft.EntityFrameworkCore;

            namespace Shop
            {
                [System.ComponentModel.DataAnnotations.Schema.Table("stock_items")]
                public class StockItem { public int Id; }
                public class AuditEntry { }
                public class ShopContext : DbContext { public DbSet<StockItem> StockItems { get; } = new(); }

                public class InventoryService(ShopContext db)
                {
                    public int Available(IEnumerable<int> ids)
                    {
                        var total = db.StockItems.Count();
                        foreach (var id in ids)
                        {
                            total += db.StockItems.Count(s => s.Id == id);
                        }

                        return total + ids.Select(id => db.Set<AuditEntry>().Count()).Sum();
                    }

                    public void Restock(StockItem[] items, CancellationToken token)
                    {
                        for (var i = 0; i < items.Length; i++)
                        {
                            db.StockItems.Add(items[i]);
                        }

                        while (!token.IsCancellationRequested)
                        {
                            db.StockItems.Count();
                        }
                    }
                }
            }
            """);

        Assert.Equal(
            [
                "InventoryService.Available reads stock_items inside a foreach loop",
                "InventoryService.Available reads AuditEntry inside a linq loop",
                "InventoryService.Restock writes stock_items inside a for loop",
            ],
            diagnostics.Where(d => d.Id == "SLDATA001").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task Calls_through_dynamic_and_reflection_are_reported()
    {
        var diagnostics = await AnalyzeAsync("""
            namespace Shop
            {
                public class PluginLoader
                {
                    public object? Describe(dynamic plugin, System.Type type)
                    {
                        plugin.Describe();
                        return System.Activator.CreateInstance(type);
                    }
                }
            }
            """);

        Assert.Equal(
            [
                "PluginLoader.Describe calls Describe through dynamic dispatch",
                "PluginLoader.Describe calls Activator.CreateInstance through reflection",
            ],
            diagnostics.Where(d => d.Id == "SLDYN001").Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(params string[] sources)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "Sample",
            sources.Select(s => CSharpSyntaxTree.ParseText(s, cancellationToken: TestContext.Current.CancellationToken)),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));

        DiagnosticAnalyzer[] analyzers = [new CycleAnalyzer(), new QueryInLoopAnalyzer(), new DynamicInvocationAnalyzer()];
        var diagnostics = await compilation.WithAnalyzers([.. analyzers]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return [.. diagnostics.OrderBy(d => d.Location.SourceSpan.Start)];
    }
}
