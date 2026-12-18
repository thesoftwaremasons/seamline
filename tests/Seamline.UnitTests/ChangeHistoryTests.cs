using Seamline.Discovery;

namespace Seamline.UnitTests;

public class ChangeHistoryTests
{
    [Fact]
    public void Keeps_commits_that_touch_two_or_more_source_files()
    {
        var log = "\u001e\n\nsrc/A.cs\nsrc/B.cs\nREADME.md\n\u001e\n\nsrc/A.cs\n\u001e\n\nsrc\\C.cs\nsrc/A.cs\n";

        var history = ChangeHistory.Parse(log);

        Assert.Equal(3, history.CommitsRead);
        Assert.Equal(2, history.Commits.Count);
        Assert.Equal(["src/A.cs", "src/B.cs"], history.Commits[0]);
        Assert.Equal(["src/A.cs", "src/C.cs"], history.Commits[1]);
    }

    [Fact]
    public void Ignores_bulk_commits()
    {
        var files = string.Join('\n', Enumerable.Range(0, 5).Select(i => $"F{i}.cs"));

        var history = ChangeHistory.Parse($"\u001e\n\n{files}\n", maxFilesPerCommit: 4);

        Assert.Equal(1, history.CommitsRead);
        Assert.Empty(history.Commits);
    }
}
