using LocalReview.Models;

namespace LocalReview.Applications.Tests;

/// <summary>リポジトリは <see cref="SampleRepository"/> を使う。</summary>
public sealed class PullServiceTests {
    [Fact]
    public async Task Headを省略すると今のブランチで起票する() {
        var (service, _, store, notifier) = Create();

        var result = await service.CreateAsync(Request(head: null), Token);

        var pull = result.Pull!;
        Assert.Equal("my-branch", pull.Head);
        Assert.Equal("main", pull.Base);
        Assert.Equal(SampleRepository.CommonDirectory, pull.CommonDirectory);
        Assert.Equal(SampleRepository.WorkTreeRoot, pull.WorkTreeRoot);
        Assert.Single(store.Book.Pulls);
        Assert.Equal([pull.Id], notifier.ChangedPulls);
    }

    [Fact]
    public async Task タイトルとDescriptionの前後の空白を除き改行をLFにそろえる() {
        var (service, _, _, _) = Create();

        var pull = (await service.CreateAsync(Request(title: "  修正する  ", body: "\r\n1行目\r\n2行目\r\n"), Token)).Pull!;

        Assert.Equal("修正する", pull.Title);
        Assert.Equal("1行目\n2行目", pull.Body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1行目\n2行目")]
    public async Task 空や複数行のタイトルは拒否する(string title) {
        var (service, _, _, _) = Create();

        await Assert.ThrowsAsync<ReviewException>(() => service.CreateAsync(Request(title: title), Token));
    }

    [Fact]
    public async Task BaseとHeadが同じなら拒否する() {
        var (service, _, _, _) = Create();

        await Assert.ThrowsAsync<ReviewException>(() => service.CreateAsync(Request(baseBranch: "my-branch"), Token));
    }

    [Fact]
    public async Task 存在しないブランチは拒否する() {
        var (service, _, _, _) = Create();

        await Assert.ThrowsAsync<ReviewException>(() => service.CreateAsync(Request(head: "no-such"), Token));
        await Assert.ThrowsAsync<ReviewException>(() => service.CreateAsync(Request(baseBranch: "no-such"), Token));
    }

    [Fact]
    public async Task Headはリモート追跡ブランチを受け付けない() {
        var (service, _, _, _) = Create();

        await Assert.ThrowsAsync<ReviewException>(() => service.CreateAsync(Request(head: "origin/main", baseBranch: "dep"), Token));
    }

    [Fact]
    public async Task detachedHEADでHeadを省略したら拒否する() {
        var (service, repository, _, _) = Create();
        repository.CurrentBranch = null;

        await Assert.ThrowsAsync<ReviewException>(() => service.CreateAsync(Request(head: null), Token));
    }

    [Fact]
    public async Task gitリポジトリの外では拒否する() {
        var (service, _, _, _) = Create();

        await Assert.ThrowsAsync<ReviewException>(() => service.CreateAsync(Request() with { Directory = @"D:\elsewhere" }, Token));
    }

    [Fact]
    public async Task 書き換えは指定した項目だけ変えて更新日時を進める() {
        var (service, _, _, _) = Create();
        var created = (await service.CreateAsync(Request(), Token)).Pull!;

        var edited = await service.EditAsync(created.Id, new EditPullRequest(null, "新しい本文", "dep"), Token);

        Assert.Equal(created.Title, edited.Title);
        Assert.Equal("新しい本文", edited.Body);
        Assert.Equal("dep", edited.Base);
    }

    [Fact]
    public async Task アーカイブ済みのPRは書き換えられない() {
        var (service, _, store, _) = Create();
        var created = (await service.CreateAsync(Request(), Token)).Pull!;
        store.Book = store.Book.Replace(created.Id, pull => pull with { State = PullState.Archived })!.Value.Book;

        await Assert.ThrowsAsync<PullArchivedException>(() => service.EditAsync(created.Id, new EditPullRequest("x", null, null), Token));
    }

    [Fact]
    public async Task 存在しないPRは見つからないエラーにする() {
        var (service, _, _, _) = Create();

        await Assert.ThrowsAsync<PullNotFoundException>(() => service.GetAsync("p-9", Token));
    }

    [Fact]
    public async Task アーカイブしたPRは戻せる() {
        var (service, _, _, notifier) = Create();
        var created = (await service.CreateAsync(Request(), Token)).Pull!;

        var archived = await service.ChangeStateByHumanAsync(created.Id, PullState.Archived, Token);
        var restored = await service.UnarchiveByAgentAsync(created.Id, Token);

        Assert.Equal(PullState.Archived, archived.State);
        Assert.Equal(PullState.Active, restored.State);
        Assert.Equal([created.Id, created.Id, created.Id], notifier.ChangedPulls);
    }

    [Fact]
    public async Task 同じHeadのアクティブなPRがあれば戻すときにエラーにする() {
        var (service, _, _, _) = Create();
        var first = (await service.CreateAsync(Request(), Token)).Pull!;
        await service.ChangeStateByHumanAsync(first.Id, PullState.Archived, Token);
        var second = (await service.CreateAsync(Request(), Token)).Pull!;

        var exception = await Assert.ThrowsAsync<DuplicatePullException>(() => service.UnarchiveByAgentAsync(first.Id, Token));
        Assert.Equal(second.Id, exception.ExistingPullId);
    }

    [Fact]
    public async Task ClaudeはリモートPRをアクティブに戻さない() {
        var (service, _, _, _) = Create();
        var created = (await service.CreateAsync(Request(), Token)).Pull!;
        await service.ChangeStateByHumanAsync(created.Id, PullState.Remote, Token);

        var result = await service.UnarchiveByAgentAsync(created.Id, Token);

        Assert.Equal(PullState.Remote, result.State);
    }

    [Fact]
    public async Task リモートPRは書き換えられる() {
        var (service, _, _, _) = Create();
        var created = (await service.CreateAsync(Request(), Token)).Pull!;
        await service.ChangeStateByHumanAsync(created.Id, PullState.Remote, Token);

        var edited = await service.EditAsync(created.Id, new EditPullRequest("新しいタイトル", null, null), Token);

        Assert.Equal("新しいタイトル", edited.Title);
    }

    [Fact]
    public async Task 同じHeadのリモートPRがあれば起票しない() {
        var (service, _, _, _) = Create();
        var first = (await service.CreateAsync(Request(), Token)).Pull!;
        await service.ChangeStateByHumanAsync(first.Id, PullState.Remote, Token);

        var second = await service.CreateAsync(Request(), Token);

        Assert.Null(second.Pull);
        Assert.Equal(first.Id, second.Duplicate!.Id);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CreatePullRequest Request(string baseBranch = "main", string? head = "my-branch", string title = "修正する", string? body = null) {
        return new CreatePullRequest(SampleRepository.WorkTreeRoot, baseBranch, head, title, body);
    }

    private static (PullService Service, SampleRepository Repository, MemoryBookStore<PullBook> Store, RecordingNotifier Notifier) Create() {
        var repository = new SampleRepository();
        var store = new MemoryBookStore<PullBook>(PullBook.Empty);
        var notifier = new RecordingNotifier();
        return (TestServices.CreatePullService(store, repository, notifier), repository, store, notifier);
    }
}
