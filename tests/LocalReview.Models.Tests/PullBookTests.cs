namespace LocalReview.Models.Tests;

public sealed class PullBookTests {
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 起票するとIDを順に振ってアクティブにする() {
        var (book, first) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);
        var (_, second) = book.Create(Draft("repo", "feature/b"), Now);

        Assert.Equal("p-1", first.Pull!.Id);
        Assert.Equal("p-2", second.Pull!.Id);
        Assert.Equal(PullState.Active, first.Pull.State);
    }

    [Fact]
    public void 同じリポジトリで同じHeadのアクティブなPRがあれば起票しない() {
        var (book, first) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);

        var (after, second) = book.Create(Draft("repo", "feature/a"), Now);

        Assert.Null(second.Pull);
        Assert.Equal(first.Pull!.Id, second.Duplicate!.Id);
        Assert.Same(book, after);
    }

    [Fact]
    public void 別のリポジトリなら同じHeadでも起票する() {
        var (book, _) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);

        var (_, second) = book.Create(Draft("other-clone", "feature/a"), Now);

        Assert.NotNull(second.Pull);
    }

    [Fact]
    public void 同じHeadのPRがアーカイブ済みなら起票してそのPRを知らせる() {
        var (book, first) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);
        book = book.Replace(first.Pull!.Id, pull => pull with { State = PullState.Archived })!.Value.Book;

        var (_, second) = book.Create(Draft("repo", "feature/a"), Now);

        Assert.Equal("p-2", second.Pull!.Id);
        Assert.Equal("p-1", second.ArchivedSameHead!.Id);
    }

    [Fact]
    public void 存在しないPRは置き換えない() {
        Assert.Null(PullBook.Empty.Replace("p-9", pull => pull));
    }

    private static PullDraft Draft(string repositoryKey, string head) {
        return new PullDraft(repositoryKey, $@"C:\{repositoryKey}\.git", $@"C:\{repositoryKey}", "タイトル", "本文", "main", head);
    }
}
