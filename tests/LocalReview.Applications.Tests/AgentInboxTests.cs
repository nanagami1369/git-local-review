using LocalReview.Models;

namespace LocalReview.Applications.Tests;

/// <summary>PR は p-1（リポジトリ repo-a）、p-2（リポジトリ repo-b）、p-3（リポジトリ repo-a の別の worktree のブランチ）。</summary>
public sealed class AgentInboxTests {
    private static readonly HashSet<string> Pull1 = ["p-1"];

    private static readonly HashSet<string> Pull2 = ["p-2"];

    private static readonly HashSet<string> Pull3 = ["p-3"];

    [Fact]
    public async Task 届けていない変化があればすぐに返して届けたことにする() {
        var harness = Harness.Create();
        harness.ChangeState("p-1", PullState.Archived, Actor.Human);

        var result = await harness.Inbox.WaitAsync(Pull1, Token);

        Assert.False(result.IsBusy);
        var item = Assert.Single(result.PullEvents);
        Assert.Equal(("p-1", PullState.Archived), (item.Pull.Id, item.State));
        Assert.Empty(harness.Pulls.Book.CollectUndeliveredStateChanges(new HashSet<string>(["p-1"])));
    }

    [Fact]
    public async Task 変化がなければ人が変えるまで待つ() {
        var harness = Harness.Create();

        var waiting = harness.Inbox.WaitAsync(Pull1, Token);
        await Task.Delay(50, Token);
        Assert.False(waiting.IsCompleted);
        Assert.True(harness.Inbox.IsWaiting("p-1"));

        harness.ChangeState("p-1", PullState.Archived, Actor.Human);
        harness.Inbox.NotifyArrival();
        var result = await waiting.WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.Single(result.PullEvents);
        Assert.False(harness.Inbox.IsWaiting("p-1"));
        Assert.Equal([["p-1"], []], harness.Notifier.WaitingChanges);
    }

    [Fact]
    public async Task 待ち受けていないPRの変化は返さず残す() {
        var harness = Harness.Create();
        harness.ChangeState("p-2", PullState.Archived, Actor.Human);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var waiting = harness.Inbox.WaitAsync(Pull1, cancellation.Token);
        await Task.Delay(50, Token);

        Assert.False(waiting.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Single(harness.Pulls.Book.CollectUndeliveredStateChanges(new HashSet<string>(["p-2"])));
    }

    [Fact]
    public async Task 同じPRを待ち受けられるのは1つだけ() {
        var harness = Harness.Create();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var first = harness.Inbox.WaitAsync(Pull1, cancellation.Token);
        var second = await harness.Inbox.WaitAsync(new HashSet<string>(["p-1", "p-2"]), Token);

        Assert.True(second.IsBusy);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(harness.Inbox.IsWaiting("p-1"));
    }

    [Fact]
    public async Task 別のリポジトリのPRなら同時に待ち受けられる() {
        var harness = Harness.Create();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var first = harness.Inbox.WaitAsync(Pull1, cancellation.Token);
        harness.ChangeState("p-2", PullState.Archived, Actor.Human);
        var second = await harness.Inbox.WaitAsync(Pull2, Token);

        Assert.False(second.IsBusy);
        Assert.Equal("p-2", Assert.Single(second.PullEvents).Pull.Id);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
    }

    [Fact]
    public async Task 同じリポジトリでも別のPRなら別々に待ち受け変化は自分のPRにだけ届く() {
        var harness = Harness.Create();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var first = harness.Inbox.WaitAsync(Pull1, cancellation.Token);
        harness.ChangeState("p-3", PullState.Archived, Actor.Human);
        harness.Inbox.NotifyArrival();
        var second = await harness.Inbox.WaitAsync(Pull3, Token);

        Assert.False(second.IsBusy);
        Assert.Equal("p-3", Assert.Single(second.PullEvents).Pull.Id);
        await Task.Delay(50, Token);
        Assert.False(first.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
    }

    [Fact]
    public async Task Claude自身が戻した変化は返さない() {
        var harness = Harness.Create();
        harness.ChangeState("p-1", PullState.Archived, Actor.Human);
        harness.ChangeState("p-1", PullState.Active, Actor.Agent);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var waiting = harness.Inbox.WaitAsync(Pull1, cancellation.Token);
        await Task.Delay(50, Token);

        Assert.False(waiting.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Harness {
        private Harness() {
            var pulls = new[] { Pull("p-1", "repo-a", "feature/a"), Pull("p-2", "repo-b", "feature/b"), Pull("p-3", "repo-a", "feature/c") };
            Pulls = new MemoryBookStore<PullBook>(new PullBook(3, pulls));
            Notifier = new RecordingNotifier();
            Inbox = new AgentInbox(Pulls, Notifier, new InstantTimeProvider());
        }

        public MemoryBookStore<PullBook> Pulls { get; }

        public RecordingNotifier Notifier { get; }

        public AgentInbox Inbox { get; }

        public static Harness Create() {
            return new Harness();
        }

        public void ChangeState(string pullId, PullState state, Actor changedBy) {
            Pulls.Book = Pulls.Book.ChangeState(pullId, state, changedBy, DateTimeOffset.UnixEpoch)!.Value.Book;
        }

        private static PullRequest Pull(string id, string repositoryKey, string head) {
            return new PullRequest(
                id, repositoryKey, $@"C:\{repositoryKey}\.git", $@"C:\{repositoryKey}", "タイトル", "", "main", head,
                PullState.Active, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null);
        }
    }

    /// <summary>待ち時間をすぐに終わらせる時間の取得元。変化をまとめて返すための待ちを飛ばす。</summary>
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
