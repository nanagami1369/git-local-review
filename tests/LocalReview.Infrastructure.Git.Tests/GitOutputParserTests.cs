using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Infrastructure.Git.Tests;

public sealed class GitOutputParserTests {
    [Fact]
    public void Rawは変更の種類とパスとSHAを読む() {
        const string Zero = "0000000000000000000000000000000000000000";
        const string Old = "1111111111111111111111111111111111111111";
        const string New = "2222222222222222222222222222222222222222";
        var output =
            $":100644 100644 {Old} {Zero} M\0a.txt\0" +
            $":100644 100644 {Old} {New} R087\0before.txt\0after.txt\0" +
            $":100644 000000 {Old} {Zero} D\0src/gone.cs\0" +
            $":000000 100644 {Zero} {New} A\0日本語.md\0" +
            $":160000 160000 {Old} {New} M\0libs/sub\0";

        var result = GitOutputParser.ParseRaw(output);

        Assert.Equal(5, result.Count);
        Assert.Equal(new RawDiffEntry("a.txt", null, FileChangeKind.Modified, Old, Zero, "100644"), result[0]);
        Assert.Equal(new RawDiffEntry("after.txt", "before.txt", FileChangeKind.Renamed, Old, New, "100644"), result[1]);
        Assert.Equal(FileChangeKind.Deleted, result[2].Kind);
        Assert.Equal("日本語.md", result[3].Path);
        Assert.True(result[4].IsSubmodule);
    }

    [Fact]
    public void NumStatは名前の変更とバイナリを読む() {
        var output = "3\t1\ta.txt\0" + "1\t0\t\0before.txt\0after.txt\0" + "-\t-\tdata.bin\0";

        var result = GitOutputParser.ParseNumStat(output);

        Assert.Equal((3, 1), result["a.txt"]);
        Assert.Equal((1, 0), result["after.txt"]);
        Assert.Equal((null, null), result["data.bin"]);
    }

    [Fact]
    public void 空の出力は空の一覧になる() {
        Assert.Empty(GitOutputParser.ParseRaw(""));
        Assert.Empty(GitOutputParser.ParseNumStat(""));
        Assert.Empty(GitOutputParser.ParsePathList(""));
    }

    [Fact]
    public void ユニファイド形式の行番号を数える() {
        var output = """
            diff --git a/a.txt b/a.txt
            index 1111111..2222222 100644
            --- a/a.txt
            +++ b/a.txt
            @@ -1,3 +1,4 @@
             line1
            -line2
            +line2 changed
             line3
            +line4

            """;

        var diff = GitOutputParser.ParseUnifiedDiff(output);

        Assert.False(diff.IsBinary);
        var hunk = Assert.Single(diff.Hunks);
        Assert.Equal((1, 1), (hunk.OldStart, hunk.NewStart));
        Assert.Collection(
            hunk.Lines,
            line => Assert.Equal(new DiffLine(DiffLineKind.Context, 1, 1, "line1"), line),
            line => Assert.Equal(new DiffLine(DiffLineKind.Deleted, 2, null, "line2"), line),
            line => Assert.Equal(new DiffLine(DiffLineKind.Added, null, 2, "line2 changed"), line),
            line => Assert.Equal(new DiffLine(DiffLineKind.Context, 3, 3, "line3"), line),
            line => Assert.Equal(new DiffLine(DiffLineKind.Added, null, 4, "line4"), line));
    }

    [Fact]
    public void 複数のハンクと省略形の見出しを読む() {
        var output = "@@ -5 +5 @@\n-a\n+b\n@@ -20,2 +20,2 @@\n x\n y\n";

        var diff = GitOutputParser.ParseUnifiedDiff(output);

        Assert.Equal(2, diff.Hunks.Count);
        Assert.Equal((5, 5), (diff.Hunks[0].OldStart, diff.Hunks[0].NewStart));
        Assert.Equal(21, diff.Hunks[1].Lines[1].NewNumber);
    }

    [Fact]
    public void 空行と改行コードと末尾改行なしの注記を扱う() {
        var output = "@@ -1,2 +1,2 @@\r\n \r\n-old\r\n\\ No newline at end of file\r\n+new\r\n\\ No newline at end of file\r\n";

        var diff = GitOutputParser.ParseUnifiedDiff(output);

        var lines = Assert.Single(diff.Hunks).Lines;
        Assert.Equal(3, lines.Count);
        Assert.Equal("", lines[0].Text);
        Assert.Equal("old", lines[1].Text);
        Assert.Equal("new", lines[2].Text);
    }

    [Fact]
    public void ハンクの中身が記号で始まる行も内容として読む() {
        var output = "@@ -1 +1 @@\n-@@ not a header\n+--- not a header\n";

        var lines = Assert.Single(GitOutputParser.ParseUnifiedDiff(output).Hunks).Lines;

        Assert.Equal("@@ not a header", lines[0].Text);
        Assert.Equal("--- not a header", lines[1].Text);
    }

    [Fact]
    public void バイナリの表記があればバイナリとして返す() {
        var output = "diff --git a/x.png b/x.png\nindex 1..2 100644\nBinary files a/x.png and b/x.png differ\n";

        Assert.True(GitOutputParser.ParseUnifiedDiff(output).IsBinary);
    }

    [Fact]
    public void 作業ツリーの一覧はパスとブランチを読みbareとdetachedを区別する() {
        var output = string.Join('\0',
            "worktree C:/repo/.git", "bare", "",
            "worktree C:/repo-main", "HEAD 1111", "branch refs/heads/main", "",
            "worktree C:/repo-feature", "HEAD 2222", "branch refs/heads/feature/a", "",
            "worktree C:/repo-detached", "HEAD 3333", "detached", "") + "\0";

        var entries = GitOutputParser.ParseWorkTreeList(output);

        Assert.Equal(
            [
                new WorkTreeEntry(@"C:\repo-main", "main"),
                new WorkTreeEntry(@"C:\repo-feature", "feature/a"),
                new WorkTreeEntry(@"C:\repo-detached", null),
            ],
            entries);
    }
}
