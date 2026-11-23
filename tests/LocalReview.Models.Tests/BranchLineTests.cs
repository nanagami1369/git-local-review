namespace LocalReview.Models.Tests;

public sealed class BranchLineTests {
    [Fact]
    public void 参照名からHEADを除いてブランチとタグの目印にする() {
        var labels = CommitLabelParser.Parse("HEAD -> review-demo, tag: v0.1, origin/HEAD, origin/main, feature");

        Assert.Equal(
            [new CommitLabel("review-demo", false), new CommitLabel("v0.1", true), new CommitLabel("origin/main", false), new CommitLabel("feature", false)],
            labels);
    }

    [Fact]
    public void 参照名がなければ目印もない() {
        Assert.Empty(CommitLabelParser.Parse(""));
        Assert.Empty(CommitLabelParser.Parse("HEAD"));
    }

    [Fact]
    public void 既定の選択は分岐点から最新まで() {
        Assert.Equal(RangePointKind.MergeBase, ReviewSelection.Default.From.Kind);
        Assert.Equal(RangePointKind.Latest, ReviewSelection.Default.To.Kind);
        Assert.True(ReviewSelection.Default.HasValidKinds());
    }

    [Fact]
    public void 始まりに最新や終わりに分岐点は選べない() {
        Assert.False(new ReviewSelection(RangePoint.Latest, RangePoint.Latest).HasValidKinds());
        Assert.False(new ReviewSelection(RangePoint.MergeBase, RangePoint.MergeBase).HasValidKinds());
        Assert.False(new ReviewSelection(new RangePoint(RangePointKind.Commit, null), RangePoint.Latest).HasValidKinds());
    }
}
