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

    [Fact]
    public void 人がアーカイブすると未配信の変化として残る() {
        var (book, created) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);

        var (after, result) = book.ChangeState(created.Pull!.Id, PullState.Archived, Actor.Human, Now)!.Value;

        Assert.Equal(PullState.Archived, result.Pull!.State);
        var item = Assert.Single(after.CollectUndeliveredStateChanges(new HashSet<string>(["p-1"])));
        Assert.Equal(PullState.Archived, item.State);
        Assert.Empty(after.MarkStateChangesDelivered(["p-1"]).CollectUndeliveredStateChanges(new HashSet<string>(["p-1"])));
    }

    [Fact]
    public void Claudeが戻したらそれより前の変化も配信済みにする() {
        var (book, created) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);
        book = book.ChangeState(created.Pull!.Id, PullState.Archived, Actor.Human, Now)!.Value.Book;

        var (after, result) = book.ChangeState(created.Pull.Id, PullState.Active, Actor.Agent, Now)!.Value;

        Assert.Equal(PullState.Active, result.Pull!.State);
        Assert.Empty(after.CollectUndeliveredStateChanges(new HashSet<string>(["p-1"])));
    }

    [Fact]
    public void 同じHeadのアクティブなPRがあればアーカイブから戻さない() {
        var (book, first) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);
        book = book.ChangeState(first.Pull!.Id, PullState.Archived, Actor.Human, Now)!.Value.Book;
        var (withSecond, second) = book.Create(Draft("repo", "feature/a"), Now);

        var (after, result) = withSecond.ChangeState(first.Pull.Id, PullState.Active, Actor.Agent, Now)!.Value;

        Assert.Null(result.Pull);
        Assert.Equal(second.Pull!.Id, result.Duplicate!.Id);
        Assert.Same(withSecond, after);
    }

    [Fact]
    public void 同じHeadのリモートPRがあればアーカイブから戻さない() {
        var (book, first) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);
        book = book.ChangeState(first.Pull!.Id, PullState.Archived, Actor.Human, Now)!.Value.Book;
        var (withSecond, second) = book.Create(Draft("repo", "feature/a"), Now);
        withSecond = withSecond.ChangeState(second.Pull!.Id, PullState.Remote, Actor.Human, Now)!.Value.Book;

        var (_, result) = withSecond.ChangeState(first.Pull.Id, PullState.Remote, Actor.Human, Now)!.Value;

        Assert.Null(result.Pull);
        Assert.Equal(second.Pull.Id, result.Duplicate!.Id);
    }

    [Fact]
    public void リモートPRとアクティブは行き来できる() {
        var (book, created) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);
        book = book.ChangeState(created.Pull!.Id, PullState.Remote, Actor.Human, Now)!.Value.Book;

        var (after, result) = book.ChangeState(created.Pull.Id, PullState.Active, Actor.Human, Now)!.Value;

        Assert.Equal(PullState.Active, result.Pull!.State);
        var item = Assert.Single(after.CollectUndeliveredStateChanges(new HashSet<string>(["p-1"])));
        Assert.Equal(PullState.Active, item.State);
    }

    [Fact]
    public void すでにその状態なら変化を記録しない() {
        var (book, created) = PullBook.Empty.Create(Draft("repo", "feature/a"), Now);

        var (after, _) = book.ChangeState(created.Pull!.Id, PullState.Active, Actor.Human, Now)!.Value;

        Assert.Same(book, after);
    }

    private static PullDraft Draft(string repositoryKey, string head) {
        return new PullDraft(repositoryKey, $@"C:\{repositoryKey}\.git", $@"C:\{repositoryKey}", "タイトル", "本文", "main", head);
    }
}
