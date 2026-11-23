using LocalReview.Models;

namespace LocalReview.Applications.Tests;

/// <summary>PR は p-1（リポジトリ repo-a）と p-2（リポジトリ repo-b）。</summary>
public sealed class AgentInboxTests {
    private static readonly HashSet<string> RepositoryA = ["repo-a"];

    private static readonly HashSet<string> RepositoryB = ["repo-b"];

    [Fact]
    public async Task 届けていない発言があればすぐに返して届けたことにする() {
        var harness = Harness.Create();
        harness.AddThread("p-1");

        var result = await harness.Inbox.WaitAsync(RepositoryA, Token);

        Assert.False(result.IsBusy);
        Assert.Equal(AgentEventKind.Created, Assert.Single(result.ThreadEvents).Kind);
        Assert.Empty(harness.Threads.Book.CollectUndelivered());
    }

    [Fact]
    public async Task 発言がなければ人が書くまで待つ() {
        var harness = Harness.Create();

        var waiting = harness.Inbox.WaitAsync(RepositoryA, Token);
        await Task.Delay(50, Token);
        Assert.False(waiting.IsCompleted);
        Assert.True(harness.Inbox.IsWaiting("repo-a"));

        harness.AddThread("p-1");
        harness.Inbox.NotifyArrival();
        var result = await waiting.WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.Single(result.ThreadEvents);
        Assert.False(harness.Inbox.IsWaiting("repo-a"));
        Assert.Equal([["repo-a"], []], harness.Notifier.WaitingChanges);
    }

    [Fact]
    public async Task 待ち受けていないリポジトリの発言は返さず残す() {
        var harness = Harness.Create();
        harness.AddThread("p-2");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var waiting = harness.Inbox.WaitAsync(RepositoryA, cancellation.Token);
        await Task.Delay(50, Token);

        Assert.False(waiting.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Single(harness.Threads.Book.CollectUndelivered());
    }

    [Fact]
    public async Task 同じリポジトリを待ち受けられるのは1つだけ() {
        var harness = Harness.Create();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var first = harness.Inbox.WaitAsync(RepositoryA, cancellation.Token);
        var second = await harness.Inbox.WaitAsync(new HashSet<string>(["repo-a", "repo-b"]), Token);

        Assert.True(second.IsBusy);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(harness.Inbox.IsWaiting("repo-a"));
    }

    [Fact]
    public async Task 別のリポジトリなら同時に待ち受けられる() {
        var harness = Harness.Create();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var first = harness.Inbox.WaitAsync(RepositoryA, cancellation.Token);
        harness.AddThread("p-2");
        var second = await harness.Inbox.WaitAsync(RepositoryB, Token);

        Assert.False(second.IsBusy);
        Assert.Equal("p-2", Assert.Single(second.ThreadEvents).Thread.PullId);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
    }

    [Fact]
    public async Task 人がアーカイブしたらPRのイベントとして返す() {
        var harness = Harness.Create();
        harness.ChangeState("p-1", PullState.Archived, MessageAuthor.Human);

        var result = await harness.Inbox.WaitAsync(RepositoryA, Token);

        var item = Assert.Single(result.PullEvents);
        Assert.Equal(("p-1", PullState.Archived), (item.Pull.Id, item.State));
        Assert.Empty(harness.Pulls.Book.CollectUndeliveredStateChanges(new HashSet<string>(["p-1"])));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Harness {
        private Harness() {
            var pulls = new[] { Pull("p-1", "repo-a", "feature/a"), Pull("p-2", "repo-b", "feature/b") };
            Pulls = new MemoryBookStore<PullBook>(new PullBook(2, pulls));
            Threads = new MemoryBookStore<ThreadBook>(ThreadBook.Empty);
            Notifier = new RecordingNotifier();
            Inbox = new AgentInbox(Threads, Pulls, Notifier, new InstantTimeProvider());
        }

        public MemoryBookStore<PullBook> Pulls { get; }

        public MemoryBookStore<ThreadBook> Threads { get; }

        public RecordingNotifier Notifier { get; }

        public AgentInbox Inbox { get; }

        public static Harness Create() {
            return new Harness();
        }

        public void AddThread(string pullId) {
            Threads.Book = Threads.Book.Create(pullId, "a.cs", ThreadSide.New, 1, 1, ["a"], "質問", DateTimeOffset.UnixEpoch).Book;
        }

        public void ChangeState(string pullId, PullState state, MessageAuthor changedBy) {
            Pulls.Book = Pulls.Book.ChangeState(pullId, state, changedBy, DateTimeOffset.UnixEpoch)!.Value.Book;
        }

        private static PullRequest Pull(string id, string repositoryKey, string head) {
            return new PullRequest(
                id, repositoryKey, $@"C:\{repositoryKey}\.git", $@"C:\{repositoryKey}", "タイトル", "", "main", head,
                PullState.Active, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null);
        }
    }

    /// <summary>待ち時間をすぐに終わらせる時間の取得元。発言をまとめて返すための待ちを飛ばす。</summary>
    private sealed class InstantTimeProvider : TimeProvider {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            if (dueTime != Timeout.InfiniteTimeSpan) {
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
            return new NoTimer();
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
}
