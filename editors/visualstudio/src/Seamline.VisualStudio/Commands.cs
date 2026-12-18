using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace Seamline.VisualStudio;

[VisualStudioContribution]
internal sealed class AnalyzeCommand(SeamlineSession session) : Command
{
    public override CommandConfiguration CommandConfiguration => new("%Seamline.Analyze.DisplayName%")
    {
        Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
        Icon = new(ImageMoniker.KnownValues.Search, IconSettings.IconAndText),
        EnabledWhen = ActivationConstraint.SolutionState(SolutionState.FullyLoaded),
    };

    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        session.AnalyzeAsync(cancellationToken);
}

[VisualStudioContribution]
internal sealed class ReloadCommand(SeamlineSession session) : Command
{
    public override CommandConfiguration CommandConfiguration => new("%Seamline.Reload.DisplayName%")
    {
        Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
        Icon = new(ImageMoniker.KnownValues.Refresh, IconSettings.IconAndText),
        EnabledWhen = ActivationConstraint.SolutionState(SolutionState.FullyLoaded),
    };

    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        session.ReloadAsync(cancellationToken);
}

[VisualStudioContribution]
internal sealed class DashboardCommand(SeamlineSession session) : Command
{
    public override CommandConfiguration CommandConfiguration => new("%Seamline.Dashboard.DisplayName%")
    {
        Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
        Icon = new(ImageMoniker.KnownValues.Web, IconSettings.IconAndText),
        EnabledWhen = ActivationConstraint.SolutionState(SolutionState.FullyLoaded),
    };

    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        session.OpenDashboardAsync(cancellationToken);
}
