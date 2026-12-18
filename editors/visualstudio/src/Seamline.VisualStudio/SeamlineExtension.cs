using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Extensibility;

namespace Seamline.VisualStudio;

[VisualStudioContribution]
internal sealed class SeamlineExtension : Extension
{
    public override ExtensionConfiguration ExtensionConfiguration => new()
    {
        Metadata = new(
            id: "Seamline.VisualStudio.6f3b2c1e-8d4a-4f7b-9a51-2c7e0d9b4a13",
            version: ExtensionAssemblyVersion,
            publisherName: "thesoftwaremasons",
            displayName: "Seamline",
            description: "Architecture findings for .NET in the Error List: dependency cycles, N+1 queries, policy violations, runtime surprises and extraction risks, with the Seamline dashboard a click away."),
    };

    protected override void InitializeServices(IServiceCollection serviceCollection)
    {
        base.InitializeServices(serviceCollection);
        serviceCollection.AddSingleton<SeamlineSession>();
    }
}
