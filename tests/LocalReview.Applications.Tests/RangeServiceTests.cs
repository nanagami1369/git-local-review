using LocalReview.Models;

namespace LocalReview.Applications.Tests;

/// <summary>履歴は <see cref="SampleRepository"/> を使う。PR は Base が main、Head が my-branch。</summary>
public sealed class RangeServiceTests {
    [Fact]
    public async Task 既定は分岐点からHeadの作業中の変更まで() {
        var (service, repository, pull, _) = Create();

        var range = await service.GetCurrentAsync(pull, Token);

        Assert.Equal("M1", range.FromSha);
        Assert.Null(range.ToSha);
        Assert.Equal(SampleRepository.WorkTreeRoot, range.WorkTreeRoot);
        Assert.Equal(["C3", "C2", "C1"], range.Line.Select(commit => commit.Sha));
        Assert.Equal(SampleRepository.WorkTreeRoot, repository.OpenedDirectories[^1]);
    }

    [Fact]
    public async Task Headをどこでもチェックアウトしていなければ最新はHeadのコミット() {
        var (service, repository, pull, _) = Create();
        repository.WorkTrees = [new WorkTreeEntry(SampleRepository.WorkTreeRoot, "main")];

        var range = await service.GetCurrentAsync(pull, Token);

        Assert.Equal("C3", range.ToSha);
        Assert.Null(range.WorkTreeRoot);
        Assert.Equal(SampleRepository.CommonDirectory, range.GitDirectory);
    }

    [Fact]
    public async Task Baseを依存先のブランチにすると自分のコミットだけが並ぶ() {
        var (service, _, pull, _) = Create(baseBranch: "dep");

        var range = await service.GetCurrentAsync(pull, Token);

        Assert.Equal("C1", range.FromSha);
        Assert.Equal(["C3", "C2"], range.Line.Select(commit => commit.Sha));
    }

    [Fact]
    public async Task Baseはリモート追跡ブランチでもよい() {
        var (service, _, pull, _) = Create(baseBranch: "origin/main");

        var range = await service.GetCurrentAsync(pull, Token);

        Assert.Equal("M1", range.FromSha);
    }

    [Fact]
    public async Task 線の上の2つのコミットの間を選ぶとPRに保存する() {
        var (service, _, pull, store) = Create();
        var selection = new ReviewSelection(RangePoint.Commit("C1"), RangePoint.Commit("C2"));

        var range = await service.ChangeAsync(pull.Id, selection, Token);

        Assert.Equal(("C1", "C2"), (range.FromSha, range.ToSha));
        Assert.Equal(selection, Saved(store, pull.Id).Selection);
    }

    [Fact]
    public async Task 始まりが終わりより新しい範囲はエラーにして保存しない() {
        var (service, _, pull, store) = Create();
        var selection = new ReviewSelection(RangePoint.Commit("C3"), RangePoint.Commit("C1"));

        await Assert.ThrowsAsync<ReviewException>(() => service.ChangeAsync(pull.Id, selection, Token));
        Assert.Null(Saved(store, pull.Id).Selection);
    }

    [Fact]
    public async Task 線の上にないコミットはエラーにする() {
        var (service, _, pull, _) = Create();
        var selection = new ReviewSelection(RangePoint.Commit("M2"), RangePoint.Latest);

        await Assert.ThrowsAsync<ReviewException>(() => service.ChangeAsync(pull.Id, selection, Token));
    }

    [Fact]
    public async Task 始まりに最新は選べない() {
        var (service, _, pull, _) = Create();
        var selection = new ReviewSelection(RangePoint.Latest, RangePoint.Latest);

        await Assert.ThrowsAsync<ReviewException>(() => service.ChangeAsync(pull.Id, selection, Token));
    }

    [Fact]
    public async Task 保存した選択を次に開いたときに使う() {
        var (service, _, pull, _) = Create(selection: new ReviewSelection(RangePoint.MergeBase, RangePoint.Commit("C2")));

        var range = await service.GetCurrentAsync(pull, Token);

        Assert.Equal("C2", range.ToSha);
    }

    [Fact]
    public async Task 保存したコミットが線から消えていたら既定に戻す() {
        var (service, _, pull, _) = Create(selection: new ReviewSelection(RangePoint.Commit("rebased-away"), RangePoint.Commit("C2")));

        var range = await service.GetCurrentAsync(pull, Token);

        Assert.Equal(RangePoint.MergeBase, range.Selection.From);
        Assert.Equal("C2", range.ToSha);
    }

    [Fact]
    public async Task デフォルトの範囲は保存した選択に左右されない() {
        var (service, _, pull, _) = Create(selection: new ReviewSelection(RangePoint.Commit("C1"), RangePoint.Commit("C2")));

        var range = await service.GetDefaultAsync(pull, Token);

        Assert.Equal(ReviewSelection.Default, range.Selection);
    }

    [Fact]
    public async Task リセットで既定に戻す() {
        var (service, _, pull, store) = Create(selection: new ReviewSelection(RangePoint.Commit("C1"), RangePoint.Commit("C2")));

        await service.ResetAsync(pull.Id, Token);

        Assert.Equal(ReviewSelection.Default, Saved(store, pull.Id).Selection);
    }

    [Fact]
    public async Task Headのブランチが消えていたらエラーにする() {
        var (service, repository, pull, _) = Create();
        repository.Refs.Remove("refs/heads/my-branch");

        var exception = await Assert.ThrowsAsync<ReviewException>(() => service.GetCurrentAsync(pull, Token));
        Assert.Contains("my-branch", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task リポジトリが見つからなければエラーにする() {
        var (service, repository, pull, _) = Create();
        repository.WorkTrees = null;

        await Assert.ThrowsAsync<ReviewException>(() => service.GetCurrentAsync(pull, Token));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (RangeService Service, SampleRepository Repository, PullRequest Pull, MemoryBookStore<PullBook> Store) Create(
        string baseBranch = "main", ReviewSelection? selection = null) {
        var repository = new SampleRepository();
        var pull = new PullRequest(
            "p-1", RepositoryKey.FromCommonDirectory(SampleRepository.CommonDirectory), SampleRepository.CommonDirectory, SampleRepository.WorkTreeRoot,
            "タイトル", "", baseBranch, "my-branch", PullState.Active, FixedTimeProvider.Now, FixedTimeProvider.Now, selection);
        var store = new MemoryBookStore<PullBook>(new PullBook(1, [pull]));
        var pullService = new PullService(store, repository, repository, new RecordingNotifier(), new FixedTimeProvider());
        var service = new RangeService(repository, repository, pullService);
        return (service, repository, pull, store);
    }

    private static PullRequest Saved(MemoryBookStore<PullBook> store, string pullId) {
        return store.Book.Find(pullId)!;
    }
}
