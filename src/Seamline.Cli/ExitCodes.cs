namespace Seamline.Cli;

internal static class ExitCodes
{
    public const int Success = 0;
    public const int GateFailed = 1;
    public const int AnalysisFailed = 3;
    public const int UsageError = 4;
    public const int Cancelled = 130;
}
