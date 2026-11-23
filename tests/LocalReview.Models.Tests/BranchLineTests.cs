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
    public void Baseの候補は近い順で追跡先と差分のないブランチは後ろに回す() {
        var sorted = BranchCandidateOrder.Sort([
            Candidate("main", 5),
            Candidate("origin/mine", 1, isUpstream: true),
            Candidate("same-position", 0),
            Candidate("dep", 2),
            Candidate("origin/dep", 2, isRemote: true),
        ]);

        Assert.Equal(["dep", "origin/dep", "main", "same-position", "origin/mine"], sorted.Select(candidate => candidate.Name));
    }

    [Fact]
    public void 既定の選択は分岐点から作業中の変更まで() {
        Assert.Null(ReviewSelection.Default.BaseBranch);
        Assert.Equal(RangePointKind.MergeBase, ReviewSelection.Default.From.Kind);
        Assert.Equal(RangePointKind.WorkingTree, ReviewSelection.Default.To.Kind);
        Assert.True(ReviewSelection.Default.HasValidKinds());
    }

    [Fact]
    public void 始まりに作業中の変更や終わりに分岐点は選べない() {
        Assert.False(new ReviewSelection(null, RangePoint.WorkingTree, RangePoint.WorkingTree).HasValidKinds());
        Assert.False(new ReviewSelection(null, RangePoint.MergeBase, RangePoint.MergeBase).HasValidKinds());
        Assert.False(new ReviewSelection(null, new RangePoint(RangePointKind.Commit, null), RangePoint.WorkingTree).HasValidKinds());
    }

    private static BranchCandidate Candidate(string name, int commitsSinceFork, bool isRemote = false, bool isUpstream = false) {
        return new BranchCandidate(name, isRemote, commitsSinceFork, false, isUpstream, false);
    }
}
