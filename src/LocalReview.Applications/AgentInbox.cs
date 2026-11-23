using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>lr wait が受信した結果。</summary>
/// <param name="IsBusy">別の lr wait がすでに待機していたなら <see langword="true"/>。このとき <paramref name="Events"/> は空。</param>
/// <param name="Events">Claude に配信するイベント。</param>
public sealed record AgentWaitResult(bool IsBusy, IReadOnlyList<AgentEvent> Events);

/// <summary>
/// Claude（lr wait）へユーザーのメッセージを配信する。待機できる lr wait は1つだけ。
/// 未配信のメッセージがあればすぐに返し、なければユーザーがメッセージを送信するまで待つ。
/// </summary>
/// <param name="store">スレッドのストア。</param>
/// <param name="notifier">UI への通知。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class AgentInbox(IBookStore<ThreadBook> store, IReviewNotifier notifier, TimeProvider timeProvider) {
    /// <summary>ユーザーのメッセージが来てから返すまでに待つ時間。続けて書かれたメッセージをまとめて配信するため。</summary>
    public static readonly TimeSpan BatchDelay = TimeSpan.FromSeconds(1.5);

    /// <summary>スレッドのストア。</summary>
    private readonly IBookStore<ThreadBook> _store = store;

    /// <summary>UI への通知。</summary>
    private readonly IReviewNotifier _notifier = notifier;

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary><see cref="_arrival"/> のロック。</summary>
    private readonly Lock _gate = new();

    /// <summary>ユーザーのメッセージが来たときに完了させる TaskCompletionSource。メッセージが来るたびに再生成する。</summary>
    private TaskCompletionSource _arrival = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>待機中の lr wait があれば 1。</summary>
    private int _waiting;

    /// <summary>lr wait が待機中か。</summary>
    public bool IsWaiting => Volatile.Read(ref _waiting) == 1;

    /// <summary>ユーザーがメッセージを送信したことを、待機中の lr wait に通知する。</summary>
    public void NotifyArrival() {
        TaskCompletionSource arrived;
        lock (_gate) {
            arrived = _arrival;
            _arrival = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        arrived.TrySetResult();
    }

    /// <summary>Claude に未配信のメッセージが来るまで待ち、来たら配信したことにして返す。</summary>
    /// <param name="cancellationToken">キャンセルトークン。lr wait の切断時にキャンセルされる。</param>
    /// <returns>配信するイベント。別の lr wait が待機中なら <see cref="AgentWaitResult.IsBusy"/> が <see langword="true"/>。</returns>
    public async Task<AgentWaitResult> WaitAsync(CancellationToken cancellationToken) {
        if (Interlocked.CompareExchange(ref _waiting, 1, 0) != 0) {
            return new AgentWaitResult(true, []);
        }
        _notifier.AgentWaitingChanged(true);
        try {
            while (true) {
                Task arrival;
                lock (_gate) {
                    arrival = _arrival.Task;
                }
                // 待ち始める前に来ていたメッセージを取りこぼさないよう、通知を受信する準備をしてから検証する。
                var book = await _store.LoadAsync(cancellationToken);
                if (book.CollectUndelivered().Count > 0) {
                    await Task.Delay(BatchDelay, _timeProvider, cancellationToken);
                    var events = await _store.UpdateAsync(current => {
                        var collected = current.CollectUndelivered();
                        return (current.MarkDelivered(collected.Select(item => item.Thread.Id)), collected);
                    }, cancellationToken);
                    // UI のバッジを「未配信」から「対応中」に切り替えるため、配信したスレッドを通知する。
                    foreach (var thread in events.Select(item => item.Thread)) {
                        _notifier.ThreadsChanged(thread.PullId, thread.Path);
                    }
                    return new AgentWaitResult(false, events);
                }
                await arrival.WaitAsync(cancellationToken);
            }
        } finally {
            Volatile.Write(ref _waiting, 0);
            _notifier.AgentWaitingChanged(false);
        }
    }
}
