namespace LocalReview.Models.Tests;

public sealed class SideBySideBuilderTests {
    [Fact]
    public void 変更のない行は左右の同じ行に並ぶ() {
        var diff = Diff(new DiffHunk(1, 1, [Context(1, 1, "a"), Context(2, 2, "b")]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(row.Left!.Text, row.Right!.Text));
        Assert.Equal(DiffLineKind.Context, rows[0].Left!.Kind);
    }

    [Fact]
    public void 行を足して数がずれても似ている行どうしを対にする() {
        var diff = Diff(new DiffHunk(1, 1, [
            Deleted(1, "foo(1);"), Deleted(2, "bar(2);"),
            Added(1, "log(\"start\");"), Added(2, "foo(10);"), Added(3, "bar(20);"),
        ]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Equal(3, rows.Count);
        Assert.Null(rows[0].Left);
        Assert.Equal("log(\"start\");", rows[0].Right!.Text);
        Assert.Equal(("foo(1);", "foo(10);"), (rows[1].Left!.Text, rows[1].Right!.Text));
        Assert.Equal([new TextSpan(4, 1)], rows[1].Left!.Changes);
        Assert.Equal([new TextSpan(4, 2)], rows[1].Right!.Changes);
        Assert.Equal(("bar(2);", "bar(20);"), (rows[2].Left!.Text, rows[2].Right!.Text));
        Assert.NotNull(rows[2].Right!.Changes);
    }

    [Fact]
    public void 行を消して数がずれても似ている行どうしを対にする() {
        var diff = Diff(new DiffHunk(1, 1, [
            Deleted(1, "var first = 1;"), Deleted(2, "Remove();"), Deleted(3, "var second = 2;"),
            Added(1, "var first = 10;"), Added(2, "var second = 20;"),
        ]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Equal(3, rows.Count);
        Assert.Equal(("var first = 1;", "var first = 10;"), (rows[0].Left!.Text, rows[0].Right!.Text));
        Assert.Equal("Remove();", rows[1].Left!.Text);
        Assert.Null(rows[1].Right);
        Assert.Equal(("var second = 2;", "var second = 20;"), (rows[2].Left!.Text, rows[2].Right!.Text));
        Assert.NotNull(rows[2].Left!.Changes);
    }

    [Fact]
    public void 似ていない削除行と追加行は上から順に並べる() {
        var diff = Diff(new DiffHunk(1, 1, [
            Deleted(1, "old1"), Deleted(2, "old2"), Added(1, "new1"), Added(2, "new2"), Added(3, "new3"),
        ]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Equal(3, rows.Count);
        Assert.Equal(("old1", "new1"), (rows[0].Left!.Text, rows[0].Right!.Text));
        Assert.Equal(("old2", "new2"), (rows[1].Left!.Text, rows[1].Right!.Text));
        Assert.Null(rows[2].Left);
        Assert.Equal("new3", rows[2].Right!.Text);
    }

    [Fact]
    public void 削除だけの行は右側を空欄にする() {
        var diff = Diff(new DiffHunk(1, 1, [Context(1, 1, "a"), Deleted(2, "gone"), Context(3, 2, "b")]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Equal(3, rows.Count);
        Assert.Equal("gone", rows[1].Left!.Text);
        Assert.Null(rows[1].Right);
    }

    [Fact]
    public void 追加の後に削除が続く場合は別の組として扱う() {
        var diff = Diff(new DiffHunk(1, 1, [Added(1, "new"), Deleted(1, "old")]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Equal(2, rows.Count);
        Assert.Null(rows[0].Left);
        Assert.Equal("new", rows[0].Right!.Text);
        Assert.Equal("old", rows[1].Left!.Text);
        Assert.Null(rows[1].Right);
    }

    [Fact]
    public void ハンクの前と間に省略位置を置く() {
        var diff = Diff(
            new DiffHunk(10, 10, [Context(10, 10, "a")]),
            new DiffHunk(20, 20, [Context(20, 20, "b")]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Equal(4, rows.Count);
        Assert.True(rows[0].IsGap);
        Assert.False(rows[1].IsGap);
        Assert.True(rows[2].IsGap);
        Assert.False(rows[3].IsGap);
    }

    [Fact]
    public void 先頭から始まるハンクには省略位置を置かない() {
        var diff = Diff(new DiffHunk(0, 1, [Added(1, "new")]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Single(rows);
        Assert.False(rows[0].IsGap);
    }

    [Fact]
    public void 対にした削除行と追加行には行の中で変わった範囲を付ける() {
        var diff = Diff(new DiffHunk(1, 1, [
            Context(1, 1, "a"), Deleted(2, "x = 1;"), Added(2, "x = 2;"), Added(3, "y = 3;"),
        ]));

        var rows = SideBySideBuilder.Build(diff);

        Assert.Null(rows[0].Left!.Changes);
        Assert.Equal([new TextSpan(4, 1)], rows[1].Left!.Changes);
        Assert.Equal([new TextSpan(4, 1)], rows[1].Right!.Changes);
        Assert.Null(rows[2].Right!.Changes);
    }

    private static FileDiff Diff(params DiffHunk[] hunks) {
        return new FileDiff(false, hunks);
    }

    private static DiffLine Context(int oldNumber, int newNumber, string text) {
        return new DiffLine(DiffLineKind.Context, oldNumber, newNumber, text);
    }

    private static DiffLine Deleted(int oldNumber, string text) {
        return new DiffLine(DiffLineKind.Deleted, oldNumber, null, text);
    }

    private static DiffLine Added(int newNumber, string text) {
        return new DiffLine(DiffLineKind.Added, null, newNumber, text);
    }
}
