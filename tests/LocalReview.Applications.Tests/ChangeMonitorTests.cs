using System.Threading.Channels;
using LocalReview.Models;

namespace LocalReview.Applications.Tests;

public sealed class ChangeMonitorTests {
    [Fact]
    public async Task 除外されていないファイルが変われば通知する() {
        await using var harness = Harness.Start(ignored: ["bin/a.dll"]);

        harness.Monitor.Report("src/a.cs");
        await harness.SettleAsync();

        await harness.Notifier.WaitForNotificationAsync();
    }

    [Fact]
    public async Task 続けて起きた変化は1回の判定にまとめる() {
        await using var harness = Harness.Start(ignored: []);

        harness.Monitor.Report("src/a.cs");
        harness.Monitor.Report("src/b.cs");
        harness.Monitor.Report("src/a.cs");
        await harness.SettleAsync();
        await harness.Notifier.WaitForNotificationAsync();

        Assert.Equal(["src/a.cs", "src/b.cs"], Assert.Single(harness.Repository.Queried).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task 除外されたファイルだけの変化は通知しない() {
        await using var harness = Harness.Start(ignored: ["bin/a.dll", "obj/b.json"]);

        harness.Monitor.Report("bin/a.dll");
        harness.Monitor.Report("obj/b.json");
        await harness.SettleAsync();
        await harness.Repository.WaitForQueryAsync();
        harness.Monitor.Report("src/a.cs");
        await harness.SettleAsync();
        await harness.Notifier.WaitForNotificationAsync();

        Assert.Equal(1, harness.Notifier.Count);
    }

    [Fact]
    public async Task gitの内部ファイルは除外の判定に回さない() {
        await using var harness = Harness.Start(ignored: []);

        harness.Monitor.Report(".git/index");
        harness.Monitor.Report(".git/objects/ab/cdef");
        harness.Monitor.Report("src/a.cs");
        await harness.SettleAsync();
        await harness.Notifier.WaitForNotificationAsync();

        Assert.Equal(["src/a.cs"], Assert.Single(harness.Repository.Queried));
    }

    [Fact]
    public async Task ブランチが動けば除外の判定をせずに通知する() {
        await using var harness = Harness.Start(ignored: []);

        harness.Monitor.Report(".git/refs/heads/main");
        await harness.SettleAsync();
        await harness.Notifier.WaitForNotificationAsync();

        Assert.Empty(harness.Repository.Queried);
    }

    [Fact]
    public async Task 変化を取りこぼしたら通知する() {
        await using var harness = Harness.Start(ignored: []);

        harness.Monitor.Report(null);
        await harness.SettleAsync();
        await harness.Notifier.WaitForNotificationAsync();

        Assert.Empty(harness.Repository.Queried);
    }

    [Fact]
    public async Task 除外の判定に失敗したら通知する() {
        await using var harness = Harness.Start(ignored: [], failQuery: true);

        harness.Monitor.Report("sub/a.cs");
        await harness.SettleAsync();

        await harness.Notifier.WaitForNotificationAsync();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    /// <summary>監視ループを動かし、テストの終わりに止める。</summary>
    private sealed class Harness : IAsyncDisposable {
        private readonly ManualTimeProvider _time;
        private readonly CancellationTokenSource _cancellation;
        private readonly Task _running;

        private Harness(FakeGitRepository repository, FakeNotifier notifier) {
            Repository = repository;
            Notifier = notifier;
            _time = new ManualTimeProvider();
            Monitor = new ChangeMonitor(repository, notifier, _time);
            _cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
            _running = Monitor.RunAsync(_cancellation.Token);
        }

        public ChangeMonitor Monitor { get; }

        public FakeGitRepository Repository { get; }

        public FakeNotifier Notifier { get; }

        public static Harness Start(IReadOnlyList<string> ignored, bool failQuery = false) {
            return new Harness(new FakeGitRepository(ignored, failQuery), new FakeNotifier());
        }

        /// <summary>変化をまとめるための待ちを終わらせる。</summary>
        public Task SettleAsync() {
            return _time.FireNextAsync();
        }

        public async ValueTask DisposeAsync() {
            await _cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _running);
            _cancellation.Dispose();
        }
    }

    /// <summary>待ち時間をテストから終わらせる時間の取得元。終わらせるまでに届いた変化は、すべて同じ判定に入る。</summary>
    private sealed class ManualTimeProvider : TimeProvider {
        private readonly Channel<Action> _timers = Channel.CreateUnbounded<Action>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            if (dueTime != Timeout.InfiniteTimeSpan) {
                _timers.Writer.TryWrite(() => callback(state));
            }
            return new NoTimer();
        }

        public async Task FireNextAsync() {
            var fire = await _timers.Reader.ReadAsync(Token).AsTask().WaitAsync(WaitLimit, Token);
            fire();
        }

        private sealed class NoTimer : ITimer {
            public bool Change(TimeSpan dueTime, TimeSpan period) {
                return true;
            }

            public void Dispose() {
            }

            public ValueTask DisposeAsync() {
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class FakeNotifier : IReviewNotifier {
        private readonly Channel<bool> _notifications = Channel.CreateUnbounded<bool>();
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void ThreadsChanged(string path) {
        }

        public void AgentWaitingChanged(bool isWaiting) {
        }

        public void WorkTreeChanged() {
            Interlocked.Increment(ref _count);
            _notifications.Writer.TryWrite(true);
        }

        public async Task WaitForNotificationAsync() {
            await _notifications.Reader.ReadAsync(Token).AsTask().WaitAsync(WaitLimit, Token);
        }
    }

    private sealed class FakeGitRepository(IReadOnlyList<string> ignored, bool failQuery) : IGitRepository {
        private readonly Channel<bool> _queries = Channel.CreateUnbounded<bool>();

        public List<IReadOnlyList<string>> Queried { get; } = [];

        public async Task WaitForQueryAsync() {
            await _queries.Reader.ReadAsync(Token).AsTask().WaitAsync(WaitLimit, Token);
        }

        public Task<IReadOnlySet<string>> FindIgnoredAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken) {
            Queried.Add([.. paths]);
            _queries.Writer.TryWrite(true);
            if (failQuery) {
                throw new ReviewException("check-ignore に失敗");
            }
            return Task.FromResult<IReadOnlySet<string>>(paths.Where(ignored.Contains).ToHashSet(StringComparer.Ordinal));
        }

        public Task<string?> ResolveCommitAsync(string revision, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<string?> FindDefaultBranchAsync(CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<string?> FindMergeBaseAsync(string left, string right, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<HeadState?> GetHeadAsync(CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<BranchCandidate>> ListBranchCandidatesAsync(string? currentBranch, string? defaultBranch, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<LineCommit>> ListLineAsync(string mergeBaseSha, int limit, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<LineCommit> GetCommitAsync(string sha, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<FileChange>> ListChangesAsync(string baseSha, string? headSha, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }

        public Task<FileDiff> GetFileDiffAsync(string baseSha, string? headSha, FileChange change, int contextLines, CancellationToken cancellationToken) {
            throw new NotSupportedException();
        }
    }
}
