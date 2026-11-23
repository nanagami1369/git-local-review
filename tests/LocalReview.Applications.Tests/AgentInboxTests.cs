using LocalReview.Models;

namespace LocalReview.Applications.Tests;

public sealed class AgentInboxTests {
    [Fact]
    public async Task 届けていない発言があればすぐに返して届けたことにする() {
        var (inbox, store, _) = Create();
        store.Book = CreateThread(store.Book);

        var result = await inbox.WaitAsync(Token);

        Assert.False(result.IsBusy);
        Assert.Equal(AgentEventKind.Created, Assert.Single(result.Events).Kind);
        Assert.Empty(store.Book.CollectUndelivered());
    }

    [Fact]
    public async Task 発言がなければ人が書くまで待つ() {
        var (inbox, store, notifier) = Create();

        var waiting = inbox.WaitAsync(Token);
        await Task.Delay(50, Token);
        Assert.False(waiting.IsCompleted);
        Assert.True(inbox.IsWaiting);

        store.Book = CreateThread(store.Book);
        inbox.NotifyArrival();
        var result = await waiting.WaitAsync(TimeSpan.FromSeconds(5), Token);

        Assert.Single(result.Events);
        Assert.False(inbox.IsWaiting);
        Assert.Equal([true, false], notifier.WaitingChanges);
    }

    [Fact]
    public async Task 待機できるのは1つだけ() {
        var (inbox, _, _) = Create();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var first = inbox.WaitAsync(cancellation.Token);
        var second = await inbox.WaitAsync(Token);

        Assert.True(second.IsBusy);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(inbox.IsWaiting);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ThreadBook CreateThread(ThreadBook book) {
        return book.Create("p-1", "a.cs", ThreadSide.New, 1, 1, ["a"], "質問", DateTimeOffset.UnixEpoch).Book;
    }

    private static (AgentInbox Inbox, MemoryBookStore<ThreadBook> Store, RecordingNotifier Notifier) Create() {
        var store = new MemoryBookStore<ThreadBook>(ThreadBook.Empty);
        var notifier = new RecordingNotifier();
        return (new AgentInbox(store, notifier, new InstantTimeProvider()), store, notifier);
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
