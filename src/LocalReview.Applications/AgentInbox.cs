using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>lr wait が受信した結果。</summary>
/// <param name="IsBusy">待ち受ける PR のどれかを、別の lr wait がすでに待ち受けていたなら <see langword="true"/>。このときイベントは空。</param>
/// <param name="PullEvents">Claude に配信する PR の状態の変化。</param>
public sealed record AgentWaitResult(bool IsBusy, IReadOnlyList<PullStateEvent> PullEvents);

/// <summary>
/// Claude（lr wait）へ PR の状態の変化（アーカイブ、リモート PR、アクティブへの戻し）を配信する。lr wait は PR の集合を待ち受け、
/// 同じ PR を待ち受けられる lr wait は1つだけ。同じリポジトリでも別の PR なら、別の Claude Code のセッション（別の worktree など）が同時に待ち受けられる。
/// 未配信のイベントがあればすぐに返し、なければユーザーが状態を変えるまで待つ。
/// </summary>
/// <param name="pullStore">PR のストア。</param>
/// <param name="notifier">UI への通知。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class AgentInbox(IBookStore<PullBook> pullStore, IReviewNotifier notifier, TimeProvider timeProvider) {
    /// <summary>ユーザーの操作が来てから返すまでに待つ時間。続けて行われた操作をまとめて配信するため。</summary>
    public static readonly TimeSpan BatchDelay = TimeSpan.FromSeconds(1.5);

    /// <summary>PR のストア。</summary>
    private readonly IBookStore<PullBook> _pullStore = pullStore;

    /// <summary>UI への通知。</summary>
    private readonly IReviewNotifier _notifier = notifier;

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary><see cref="_arrival"/> と <see cref="_waiting"/> のロック。</summary>
    private readonly Lock _gate = new();

    /// <summary>ユーザーが PR の状態を変えたときに完了させる TaskCompletionSource。変えるたびに再生成する。</summary>
    private TaskCompletionSource _arrival = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>待ち受け中の lr wait が待ち受けている PR の ID。</summary>
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);

    /// <summary>待ち受け中の PR の ID。</summary>
    /// <returns>PR の ID の一覧。</returns>
    public IReadOnlyList<string> WaitingPulls() {
        lock (_gate) {
            return [.. _waiting];
        }
    }

    /// <summary>PR を待ち受けている lr wait があるか。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <returns>待ち受けていれば <see langword="true"/>。</returns>
    public bool IsWaiting(string pullId) {
        lock (_gate) {
            return _waiting.Contains(pullId);
        }
    }

    /// <summary>ユーザーが PR の状態を変えたことを、待ち受け中の lr wait に通知する。</summary>
    public void NotifyArrival() {
        TaskCompletionSource arrived;
        lock (_gate) {
            arrived = _arrival;
            _arrival = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        arrived.TrySetResult();
    }

    /// <summary>PR の集合で、Claude に未配信のイベントが来るまで待ち、来たら配信したことにして返す。</summary>
    /// <param name="pullIds">待ち受ける PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。lr wait の切断時にキャンセルされる。</param>
    /// <returns>配信するイベント。別の lr wait が同じ PR を待ち受けていれば <see cref="AgentWaitResult.IsBusy"/> が <see langword="true"/>。</returns>
    public async Task<AgentWaitResult> WaitAsync(IReadOnlySet<string> pullIds, CancellationToken cancellationToken) {
        lock (_gate) {
            if (_waiting.Overlaps(pullIds)) {
                return new AgentWaitResult(true, []);
            }
            _waiting.UnionWith(pullIds);
        }
        _notifier.AgentWaitingChanged(WaitingPulls());
        try {
            while (true) {
                Task arrival;
                lock (_gate) {
                    arrival = _arrival.Task;
                }
                // 待ち始める前に来ていた変化を取りこぼさないよう、通知を受信する準備をしてから検証する。
                if (await HasUndeliveredAsync(pullIds, cancellationToken)) {
                    await Task.Delay(BatchDelay, _timeProvider, cancellationToken);
                    return await CollectAsync(pullIds, cancellationToken);
                }
                await arrival.WaitAsync(cancellationToken);
            }
        } finally {
            lock (_gate) {
                _waiting.ExceptWith(pullIds);
            }
            _notifier.AgentWaitingChanged(WaitingPulls());
        }
    }

    /// <summary>PR の集合に、Claude に未配信のイベントがあるか判定する。</summary>
    /// <param name="pullIds">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>未配信のイベントがあれば <see langword="true"/>。</returns>
    private async Task<bool> HasUndeliveredAsync(IReadOnlySet<string> pullIds, CancellationToken cancellationToken) {
        var pulls = await _pullStore.LoadAsync(cancellationToken);
        return pulls.CollectUndeliveredStateChanges(pullIds).Count > 0;
    }

    /// <summary>PR の集合の未配信のイベントを集め、配信したことにする。</summary>
    /// <param name="pullIds">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>配信するイベント。</returns>
    private async Task<AgentWaitResult> CollectAsync(IReadOnlySet<string> pullIds, CancellationToken cancellationToken) {
        var pullEvents = await _pullStore.UpdateAsync(book => {
            var collected = book.CollectUndeliveredStateChanges(pullIds);
            return (book.MarkStateChangesDelivered(collected.Select(item => item.Pull.Id)), collected);
        }, cancellationToken);
        return new AgentWaitResult(false, pullEvents);
    }
}
