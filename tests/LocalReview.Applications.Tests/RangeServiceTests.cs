using LocalReview.Models;

namespace LocalReview.Applications.Tests;

/// <summary>
/// 次の履歴を使う。my-branch は main から M1 で分岐し、C1 → C2 → C3 と進んでいる。
/// <code>
/// main:       M0──M1──M2
///                  \
/// my-branch:        C1──C2──C3 (HEAD)
/// </code>
/// </summary>
public sealed class RangeServiceTests {
    [Fact]
    public async Task 既定は既定ブランチとの分岐点から作業中の変更まで() {
        var (service, _) = Create();

        var range = await service.GetCurrentAsync(Token);

        Assert.Equal("my-branch", range.CompareBranch);
        Assert.Equal("main", range.BaseBranch);
        Assert.Equal("M1", range.FromSha);
        Assert.Null(range.ToSha);
        Assert.Equal(["C3", "C2", "C1"], range.Line.Select(commit => commit.Sha));
    }

    [Fact]
    public async Task 線の上の2つのコミットの間を選べる() {
        var (service, store) = Create();
        var selection = new ReviewSelection(null, RangePoint.Commit("C1"), RangePoint.Commit("C2"));

        var range = await service.ChangeAsync(selection, Token);

        Assert.Equal(("C1", "C2"), (range.FromSha, range.ToSha));
        Assert.Equal(selection, store.Saved["my-branch"]);
    }

    [Fact]
    public async Task 始まりが終わりより新しい範囲はエラーにする() {
        var (service, store) = Create();
        var selection = new ReviewSelection(null, RangePoint.Commit("C3"), RangePoint.Commit("C1"));

        await Assert.ThrowsAsync<ReviewException>(() => service.ChangeAsync(selection, Token));
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task 線の上にないコミットはエラーにする() {
        var (service, _) = Create();
        var selection = new ReviewSelection(null, RangePoint.Commit("M2"), RangePoint.WorkingTree);

        await Assert.ThrowsAsync<ReviewException>(() => service.ChangeAsync(selection, Token));
    }

    [Fact]
    public async Task 始まりに作業中の変更は選べない() {
        var (service, _) = Create();
        var selection = new ReviewSelection(null, RangePoint.WorkingTree, RangePoint.WorkingTree);

        await Assert.ThrowsAsync<ReviewException>(() => service.ChangeAsync(selection, Token));
    }

    [Fact]
    public async Task 選択はブランチごとに保存され次回も使われる() {
        var (service, store) = Create();
        store.Saved["my-branch"] = new ReviewSelection("dep", RangePoint.MergeBase, RangePoint.Commit("C2"));

        var range = await service.GetCurrentAsync(Token);

        Assert.Equal("dep", range.BaseBranch);
        Assert.Equal("C2", range.ToSha);
    }

    [Fact]
    public async Task 保存したコミットが線から消えていたら既定に戻す() {
        var (service, store) = Create();
        store.Saved["my-branch"] = new ReviewSelection(null, RangePoint.Commit("rebased-away"), RangePoint.Commit("C2"));

        var range = await service.GetCurrentAsync(Token);

        Assert.Equal(RangePoint.MergeBase, range.Selection.From);
        Assert.Equal("C2", range.ToSha);
    }

    [Fact]
    public async Task 保存したBaseのブランチが消えていたら既定ブランチに戻す() {
        var (service, store) = Create();
        store.Saved["my-branch"] = new ReviewSelection("deleted-branch", RangePoint.MergeBase, RangePoint.WorkingTree);

        var range = await service.GetCurrentAsync(Token);

        Assert.Equal("main", range.BaseBranch);
    }

    [Fact]
    public async Task 存在しないBaseのブランチを選ぶとエラーにする() {
        var (service, _) = Create();
        var selection = new ReviewSelection("no-such", RangePoint.MergeBase, RangePoint.WorkingTree);

        var exception = await Assert.ThrowsAsync<ReviewException>(() => service.ChangeAsync(selection, Token));
        Assert.Contains("no-such", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 既定ブランチがなければHEADを分岐点にする() {
        var (service, _) = Create(defaultBranch: null);

        var range = await service.GetCurrentAsync(Token);

        Assert.Null(range.BaseBranch);
        Assert.Equal("C3", range.FromSha);
    }

    [Fact]
    public async Task リセットで既定に戻す() {
        var (service, store) = Create();
        store.Saved["my-branch"] = new ReviewSelection("dep", RangePoint.Commit("C1"), RangePoint.Commit("C2"));

        await service.ResetAsync(Token);

        Assert.Equal(ReviewSelection.Default, store.Saved["my-branch"]);
    }

    [Fact]
    public async Task Baseの候補は近い順に並ぶ() {
        var (service, _) = Create();

        var candidates = await service.ListBaseCandidatesAsync(Token);

        Assert.Equal(["dep", "main", "origin/my-branch"], candidates.Select(candidate => candidate.Name));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (RangeService Service, FakeReviewStateStore Store) Create(string? defaultBranch = "main") {
        var store = new FakeReviewStateStore();
        return (new RangeService(new FakeGitRepository(defaultBranch), store), store);
    }

    private sealed class FakeReviewStateStore : IReviewStateStore {
        public Dictionary<string, ReviewSelection> Saved { get; } = new(StringComparer.Ordinal);

        public Task<ReviewSelection?> LoadSelectionAsync(string branchKey, CancellationToken cancellationToken) {
            return Task.FromResult(Saved.GetValueOrDefault(branchKey));
        }

        public Task SaveSelectionAsync(string branchKey, ReviewSelection selection, CancellationToken cancellationToken) {
            Saved[branchKey] = selection;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ReviewMark>> LoadMarksAsync(CancellationToken cancellationToken) {
            return Task.FromResult<IReadOnlyList<ReviewMark>>([]);
        }

        public Task SaveMarkAsync(ReviewMark mark, CancellationToken cancellationToken) {
            return Task.CompletedTask;
        }

        public Task<string?> LoadLastFileAsync(CancellationToken cancellationToken) {
            return Task.FromResult<string?>(null);
        }

        public Task SaveLastFileAsync(string path, CancellationToken cancellationToken) {
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGitRepository(string? defaultBranch) : IGitRepository {
        private static readonly Dictionary<string, string> Refs = new(StringComparer.Ordinal) {
            ["HEAD"] = "C3",
            ["main"] = "M2",
            ["dep"] = "C1",
        };

        private static readonly Dictionary<string, string> MergeBases = new(StringComparer.Ordinal) {
            ["M2"] = "M1",
            ["C1"] = "C1",
        };

        private static readonly string[] Line = ["C3", "C2", "C1", "M1", "M0"];

        public Task<string?> ResolveCommitAsync(string revision, CancellationToken cancellationToken) {
            return Task.FromResult(Refs.GetValueOrDefault(revision));
        }

        public Task<string?> FindDefaultBranchAsync(CancellationToken cancellationToken) {
            return Task.FromResult(defaultBranch);
        }

        public Task<string?> FindMergeBaseAsync(string left, string right, CancellationToken cancellationToken) {
            return Task.FromResult(MergeBases.GetValueOrDefault(right));
        }

        public Task<HeadState?> GetHeadAsync(CancellationToken cancellationToken) {
            return Task.FromResult<HeadState?>(new HeadState("C3", "my-branch"));
        }

        public Task<IReadOnlyList<BranchCandidate>> ListBranchCandidatesAsync(string? currentBranch, string? defaultBranch, CancellationToken cancellationToken) {
            return Task.FromResult<IReadOnlyList<BranchCandidate>>([
                new BranchCandidate("origin/my-branch", true, 1, false, true, false),
                new BranchCandidate("main", false, 3, true, false, false),
                new BranchCandidate("dep", false, 2, false, false, true),
            ]);
        }

        public Task<IReadOnlyList<LineCommit>> ListLineAsync(string mergeBaseSha, int limit, CancellationToken cancellationToken) {
            var commits = Line.TakeWhile(sha => sha != mergeBaseSha).Take(limit).Select(Commit).ToList();
            return Task.FromResult<IReadOnlyList<LineCommit>>(commits);
        }

        public Task<LineCommit> GetCommitAsync(string sha, CancellationToken cancellationToken) {
            return Task.FromResult(Commit(sha));
        }

        public Task<IReadOnlyList<FileChange>> ListChangesAsync(string baseSha, string? headSha, CancellationToken cancellationToken) {
            return Task.FromResult<IReadOnlyList<FileChange>>([]);
        }

        public Task<FileDiff> GetFileDiffAsync(string baseSha, string? headSha, FileChange change, int contextLines, CancellationToken cancellationToken) {
            return Task.FromResult(FileDiff.Empty);
        }

        public Task<IReadOnlySet<string>> FindIgnoredAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken) {
            return Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));
        }

        private static LineCommit Commit(string sha) {
            return new LineCommit(sha, sha, $"commit {sha}", []);
        }
    }
}
