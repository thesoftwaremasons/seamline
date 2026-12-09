namespace Seamline.Graph.Model;

public sealed record SourceLocation(string File, int StartLine, int StartColumn, int EndLine, int EndColumn)
{
    public override string ToString() => $"{File}:{StartLine}:{StartColumn}";
}
