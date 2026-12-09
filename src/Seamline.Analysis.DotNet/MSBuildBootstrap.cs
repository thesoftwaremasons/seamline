using Microsoft.Build.Locator;

namespace Seamline.Analysis.DotNet;

public static class MSBuildBootstrap
{
    private static readonly Lock Gate = new();

    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            if (!MSBuildLocator.IsRegistered)
            {
                MSBuildLocator.RegisterDefaults();
            }
        }
    }
}
