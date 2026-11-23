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

    [Fact]
    public async Task 解決するとHeadを記録し同じHeadなら記録を増やさない() {
        var (service, _, pull, store) = Create();

        await service.GetCurrentAsync(pull, Token);
        await service.GetCurrentAsync(Saved(store, pull.Id), Token);

        var record = Assert.Single(Saved(store, pull.Id).HeadRecords!);
        Assert.Equal(("C3", "M1"), (record.Sha, record.MergeBase));
    }

    [Fact]
    public async Task rebaseで外れたHeadは以前のHeadとして変更前に選べる() {
        var (service, repository, pull, store) = Create();
        await service.GetCurrentAsync(pull, Token);
        Rebase(repository);

        var range = await service.GetCurrentAsync(Saved(store, pull.Id), Token);
        var previous = Assert.Single(range.PreviousHeads);
        var changed = await service.ChangeAsync(pull.Id, new ReviewSelection(RangePoint.PreviousHead("C3"), RangePoint.Latest), Token);

        Assert.Equal(("C3", true), (previous.Sha, previous.IsAvailable));
        Assert.Equal("C3", changed.FromSha);
        Assert.Null(changed.ToSha);
    }

    [Fact]
    public async Task コミットを積んだだけなら以前のHeadにしない() {
        var (service, repository, pull, store) = Create();
        repository.Refs["refs/heads/my-branch"] = "C2";
        repository.History = ["C2", "C1", "M1", "M0"];
        await service.GetCurrentAsync(pull, Token);
        repository.Refs["refs/heads/my-branch"] = "C3";
        repository.History = ["C3", "C2", "C1", "M1", "M0"];

        var range = await service.GetCurrentAsync(Saved(store, pull.Id), Token);

        Assert.Empty(range.PreviousHeads);
        Assert.Equal(2, Saved(store, pull.Id).HeadRecords!.Count);
    }

    [Fact]
    public async Task gcされた以前のHeadは選べない() {
        var (service, repository, pull, store) = Create();
        await service.GetCurrentAsync(pull, Token);
        Rebase(repository);
        repository.Commits.Remove("C3");

        var range = await service.GetCurrentAsync(Saved(store, pull.Id), Token);

        Assert.False(Assert.Single(range.PreviousHeads).IsAvailable);
        await Assert.ThrowsAsync<ReviewException>(() =>
            service.ChangeAsync(pull.Id, new ReviewSelection(RangePoint.PreviousHead("C3"), RangePoint.Latest), Token));
    }

    [Fact]
    public async Task 選んでいた以前のHeadがサーバーの起動中にgcされたら分岐点に戻す() {
        var (service, repository, pull, store) = Create();
        await service.GetCurrentAsync(pull, Token);
        Rebase(repository);
        await service.ChangeAsync(pull.Id, new ReviewSelection(RangePoint.PreviousHead("C3"), RangePoint.Latest), Token);
        repository.Commits.Remove("C3");

        var range = await service.GetCurrentAsync(Saved(store, pull.Id), Token);

        Assert.Equal(RangePoint.MergeBase, range.Selection.From);
        Assert.Equal("M1", range.FromSha);
        Assert.False(Assert.Single(range.PreviousHeads).IsAvailable);
        var exception = await Assert.ThrowsAsync<ReviewException>(() =>
            service.ChangeAsync(pull.Id, new ReviewSelection(RangePoint.PreviousHead("C3"), RangePoint.Latest), Token));
        Assert.Contains("取得できません", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 終わりに以前のHeadは選べない() {
        var (service, _, pull, _) = Create();

        await Assert.ThrowsAsync<ReviewException>(() =>
            service.ChangeAsync(pull.Id, new ReviewSelection(RangePoint.MergeBase, RangePoint.PreviousHead("C3")), Token));
    }

    /// <summary>my-branch を main の M1 の上で作り直し、R1 → R2 にする（C1〜C3 は今のコミット列から外れる）。</summary>
    private static void Rebase(SampleRepository repository) {
        repository.Refs["refs/heads/my-branch"] = "R2";
        repository.History = ["R2", "R1", "M1", "M0"];
        repository.Commits.UnionWith(["R2", "R1"]);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (RangeService Service, SampleRepository Repository, PullRequest Pull, MemoryBookStore<PullBook> Store) Create(
        string baseBranch = "main", ReviewSelection? selection = null) {
        var repository = new SampleRepository();
        var pull = new PullRequest(
            "p-1", RepositoryKey.FromCommonDirectory(SampleRepository.CommonDirectory), SampleRepository.CommonDirectory, SampleRepository.WorkTreeRoot,
            "タイトル", "", baseBranch, "my-branch", PullState.Active, FixedTimeProvider.Now, FixedTimeProvider.Now, selection);
        var store = new MemoryBookStore<PullBook>(new PullBook(1, [pull]));
        var pullService = TestServices.CreatePullService(store, repository, new RecordingNotifier());
        var service = new RangeService(repository, repository, pullService, new FixedTimeProvider());
        return (service, repository, pull, store);
    }

    private static PullRequest Saved(MemoryBookStore<PullBook> store, string pullId) {
        return store.Book.Find(pullId)!;
    }
}
