namespace LocalReview.Models.Tests;

public sealed class WorkTreeChangesTests {
    [Theory]
    [InlineData("src/a.cs")]
    [InlineData("README.md")]
    [InlineData("src\\b.cs")]
    [InlineData(".gitignore")]
    public void 作業ツリーのファイルはファイルとして扱う(string path) {
        Assert.Equal(ChangedPathKind.WorkTreeFile, WorkTreeChanges.Classify(path));
    }

    [Theory]
    [InlineData(".git/HEAD")]
    [InlineData(".git/refs/heads/main")]
    [InlineData(".git/refs/remotes/origin/main")]
    [InlineData(".git/packed-refs")]
    [InlineData(".git\\refs\\heads\\main")]
    public void ブランチと各作業ツリーのHEADの参照は参照として扱う(string path) {
        Assert.Equal(ChangedPathKind.GitReference, WorkTreeChanges.Classify(path));
    }

    [Theory]
    [InlineData(".git")]
    [InlineData(".git/index")]
    [InlineData(".git/objects/ab/cdef")]
    [InlineData(".git/refs/heads/main.lock")]
    [InlineData(".git/HEAD.lock")]
    [InlineData(".git/logs/HEAD")]
    [InlineData(".git/FETCH_HEAD")]
    [InlineData(".git/worktrees/feature/index")]
    [InlineData(".git/worktrees/feature/HEAD.lock")]
    [InlineData("")]
    public void 差分に影響しないgitの内部ファイルは無視する(string path) {
        Assert.Equal(ChangedPathKind.Irrelevant, WorkTreeChanges.Classify(path));
    }
}
