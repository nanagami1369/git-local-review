using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>lr wait が受信した結果。</summary>
/// <param name="IsBusy">待ち受けるリポジトリのどれかを、別の lr wait がすでに待ち受けていたなら <see langword="true"/>。このとき各イベントは空。</param>
/// <param name="ThreadEvents">Claude に配信するスレッドのイベント。</param>
/// <param name="PullEvents">Claude に配信する PR の状態の変化。</param>
public sealed record AgentWaitResult(bool IsBusy, IReadOnlyList<AgentEvent> ThreadEvents, IReadOnlyList<PullStateEvent> PullEvents);

/// <summary>
/// Claude（lr wait）へユーザーのメッセージと PR の状態の変化を配信する。lr wait はリポジトリの集合を待ち受け、
/// 同じリポジトリを待ち受けられる lr wait は1つだけ。別のリポジトリなら、別の Claude Code のセッションが同時に待ち受けられる。
/// 未配信のイベントがあればすぐに返し、なければユーザーが書き込むまで待つ。
/// </summary>
/// <param name="threadStore">スレッドのストア。</param>
/// <param name="pullStore">PR のストア。</param>
/// <param name="notifier">UI への通知。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class AgentInbox(IBookStore<ThreadBook> threadStore, IBookStore<PullBook> pullStore, IReviewNotifier notifier, TimeProvider timeProvider) {
    /// <summary>ユーザーの書き込みが来てから返すまでに待つ時間。続けて書かれたメッセージをまとめて配信するため。</summary>
    public static readonly TimeSpan BatchDelay = TimeSpan.FromSeconds(1.5);

    /// <summary>スレッドのストア。</summary>
    private readonly IBookStore<ThreadBook> _threadStore = threadStore;

    /// <summary>PR のストア。</summary>
    private readonly IBookStore<PullBook> _pullStore = pullStore;

    /// <summary>UI への通知。</summary>
    private readonly IReviewNotifier _notifier = notifier;

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary><see cref="_arrival"/> と <see cref="_waiting"/> のロック。</summary>
    private readonly Lock _gate = new();

    /// <summary>ユーザーが書き込んだときに完了させる TaskCompletionSource。書き込みのたびに再生成する。</summary>
    private TaskCompletionSource _arrival = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>待ち受け中の lr wait が待ち受けているリポジトリのキー。</summary>
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);

    /// <summary>待ち受け中のリポジトリのキー。</summary>
    /// <returns>キーの一覧。</returns>
    public IReadOnlyList<string> WaitingRepositories() {
        lock (_gate) {
            return [.. _waiting];
        }
    }

    /// <summary>リポジトリを待ち受けている lr wait があるか。</summary>
    /// <param name="repositoryKey">リポジトリのキー。</param>
    /// <returns>待ち受けていれば <see langword="true"/>。</returns>
    public bool IsWaiting(string repositoryKey) {
        lock (_gate) {
            return _waiting.Contains(repositoryKey);
        }
    }

    /// <summary>ユーザーが書き込んだこと（メッセージ、スレッドの再開、PR の状態の変化）を、待ち受け中の lr wait に通知する。</summary>
    public void NotifyArrival() {
        TaskCompletionSource arrived;
        lock (_gate) {
            arrived = _arrival;
            _arrival = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        arrived.TrySetResult();
    }

    /// <summary>リポジトリの集合で、Claude に未配信のイベントが来るまで待ち、来たら配信したことにして返す。</summary>
    /// <param name="repositoryKeys">待ち受けるリポジトリのキー。</param>
    /// <param name="cancellationToken">キャンセルトークン。lr wait の切断時にキャンセルされる。</param>
    /// <returns>配信するイベント。別の lr wait が同じリポジトリを待ち受けていれば <see cref="AgentWaitResult.IsBusy"/> が <see langword="true"/>。</returns>
    public async Task<AgentWaitResult> WaitAsync(IReadOnlySet<string> repositoryKeys, CancellationToken cancellationToken) {
        lock (_gate) {
            if (_waiting.Overlaps(repositoryKeys)) {
                return new AgentWaitResult(true, [], []);
            }
            _waiting.UnionWith(repositoryKeys);
        }
        _notifier.AgentWaitingChanged(WaitingRepositories());
        try {
            while (true) {
                Task arrival;
                lock (_gate) {
                    arrival = _arrival.Task;
                }
                // 待ち始める前に来ていた書き込みを取りこぼさないよう、通知を受信する準備をしてから検証する。
                if (await HasUndeliveredAsync(repositoryKeys, cancellationToken)) {
                    await Task.Delay(BatchDelay, _timeProvider, cancellationToken);
                    return await CollectAsync(repositoryKeys, cancellationToken);
                }
                await arrival.WaitAsync(cancellationToken);
            }
        } finally {
            lock (_gate) {
                _waiting.ExceptWith(repositoryKeys);
            }
            _notifier.AgentWaitingChanged(WaitingRepositories());
        }
    }

    /// <summary>リポジトリの集合に、Claude に未配信のイベントがあるか判定する。</summary>
    /// <param name="repositoryKeys">リポジトリのキー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>未配信のイベントがあれば <see langword="true"/>。</returns>
    private async Task<bool> HasUndeliveredAsync(IReadOnlySet<string> repositoryKeys, CancellationToken cancellationToken) {
        var pulls = await _pullStore.LoadAsync(cancellationToken);
        var pullIds = PullIdsIn(pulls, repositoryKeys);
        if (pulls.CollectUndeliveredStateChanges(pullIds).Count > 0) {
            return true;
        }
        var threads = await _threadStore.LoadAsync(cancellationToken);
        return threads.CollectUndelivered().Any(item => pullIds.Contains(item.Thread.PullId));
    }

    /// <summary>リポジトリの集合の未配信のイベントを集め、配信したことにする。</summary>
    /// <param name="repositoryKeys">リポジトリのキー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>配信するイベント。</returns>
    private async Task<AgentWaitResult> CollectAsync(IReadOnlySet<string> repositoryKeys, CancellationToken cancellationToken) {
        var pullEvents = await _pullStore.UpdateAsync(book => {
            var collected = book.CollectUndeliveredStateChanges(PullIdsIn(book, repositoryKeys));
            return (book.MarkStateChangesDelivered(collected.Select(item => item.Pull.Id)), collected);
        }, cancellationToken);
        var pullIds = PullIdsIn(await _pullStore.LoadAsync(cancellationToken), repositoryKeys);
        var threadEvents = await _threadStore.UpdateAsync(book => {
            var collected = book.CollectUndelivered().Where(item => pullIds.Contains(item.Thread.PullId)).ToList();
            return (book.MarkDelivered(collected.Select(item => item.Thread.Id)), (IReadOnlyList<AgentEvent>)collected);
        }, cancellationToken);
        // UI のバッジを「未配信」から「対応中」に切り替えるため、配信したスレッドを通知する。
        foreach (var thread in threadEvents.Select(item => item.Thread)) {
            _notifier.ThreadsChanged(thread.PullId, thread.Path);
        }
        return new AgentWaitResult(false, threadEvents, pullEvents);
    }

    /// <summary>リポジトリの集合に属する PR の ID を集める。</summary>
    /// <param name="book">すべての PR。</param>
    /// <param name="repositoryKeys">リポジトリのキー。</param>
    /// <returns>PR の ID。</returns>
    private static HashSet<string> PullIdsIn(PullBook book, IReadOnlySet<string> repositoryKeys) {
        return book.Pulls
            .Where(pull => repositoryKeys.Contains(pull.RepositoryKey))
            .Select(pull => pull.Id)
            .ToHashSet(StringComparer.Ordinal);
    }
}
