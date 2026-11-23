using LocalReview.Applications;
using LocalReview.Infrastructure.IO;

namespace LocalReview.Cli.Server;

/// <summary>
/// ブラウザで開いている PR ごとに、差分の変化を監視する。同じ PR を複数のタブで開いても監視は1つにまとめ、
/// どのタブからも開かれなくなったら外す。アクティブな PR すべてに張ると、PR が増えるほど監視が増えるため。
/// </summary>
/// <param name="services">監視に使うサービス。</param>
public sealed class PullWatchRegistry(PullWatchServices services) : IDisposable {
    /// <summary>監視に使うサービス。</summary>
    private readonly PullWatchServices _services = services;

    /// <summary><see cref="_watches"/> のロック。</summary>
    private readonly Lock _gate = new();

    /// <summary>PR の ID をキーにした監視と、開いているタブの数。</summary>
    private readonly Dictionary<string, (PullWatch Watch, int Count)> _watches = new(StringComparer.Ordinal);

    /// <summary>PR の監視を始める。すでに監視していれば数を増やすだけ。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <returns>破棄すると数を減らし、0 になれば監視を外す。</returns>
    public IDisposable Acquire(string pullId) {
        lock (_gate) {
            if (_watches.TryGetValue(pullId, out var entry)) {
                _watches[pullId] = (entry.Watch, entry.Count + 1);
            } else {
                _watches[pullId] = (PullWatch.Start(pullId, _services), 1);
            }
        }
        return new Lease(this, pullId);
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (_gate) {
            foreach (var (watch, _) in _watches.Values) {
                watch.Dispose();
            }
            _watches.Clear();
        }
    }

    /// <summary>PR の監視の数を減らす。</summary>
    /// <param name="pullId">PR の ID。</param>
    private void Release(string pullId) {
        lock (_gate) {
            if (!_watches.TryGetValue(pullId, out var entry)) {
                return;
            }
            if (entry.Count > 1) {
                _watches[pullId] = (entry.Watch, entry.Count - 1);
                return;
            }
            _watches.Remove(pullId);
            entry.Watch.Dispose();
        }
    }

    /// <summary>1つのタブの監視の利用。破棄すると数を減らす。</summary>
    /// <param name="registry">登録先。</param>
    /// <param name="pullId">PR の ID。</param>
    private sealed class Lease(PullWatchRegistry registry, string pullId) : IDisposable {
        /// <summary>登録先。</summary>
        private readonly PullWatchRegistry _registry = registry;

        /// <summary>PR の ID。</summary>
        private readonly string _pullId = pullId;

        /// <summary>破棄済みなら 1。</summary>
        private int _disposed;

        /// <inheritdoc/>
        public void Dispose() {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) {
                _registry.Release(_pullId);
            }
        }
    }
}

/// <summary>PR の監視に使うサービス。</summary>
/// <param name="PullService">PR サービス。</param>
/// <param name="Locator">リポジトリの探索。</param>
/// <param name="GitFactory">git の操作を作るファクトリー。</param>
/// <param name="Watcher">フォルダーの監視。</param>
/// <param name="Notifier">UI への通知。</param>
/// <param name="TimeProvider">TimeProvider。</param>
/// <param name="AppDirectory">ログを書くフォルダー。</param>
public sealed record PullWatchServices(
    PullService PullService,
    IRepositoryLocator Locator,
    IGitRepositoryFactory GitFactory,
    IDirectoryWatcher Watcher,
    IReviewNotifier Notifier,
    TimeProvider TimeProvider,
    AppDirectory AppDirectory);

/// <summary>
/// 1つの PR の差分の変化を監視する。リポジトリの共通フォルダー（参照の変化）と、Head をチェックアウトしている作業ツリー（ファイルの変化）を見る。
/// Head をチェックアウトしている作業ツリーが変わったら、監視先を張り替える。
/// 監視が失敗しても、UI の「再読み込み」とタブに戻ったときの再取得で最新にできるので、サーバーは止めずにログに残す。
/// </summary>
public sealed class PullWatch : IDisposable {
    /// <summary>PR の ID。</summary>
    private readonly string _pullId;

    /// <summary>監視に使うサービス。</summary>
    private readonly PullWatchServices _services;

    /// <summary>監視を止めるためのキャンセル。</summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>監視の設定。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="services">監視に使うサービス。</param>
    private PullWatch(string pullId, PullWatchServices services) {
        _pullId = pullId;
        _services = services;
    }

    /// <summary>監視を始める。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="services">監視に使うサービス。</param>
    /// <returns>破棄すると監視を終える。</returns>
    public static PullWatch Start(string pullId, PullWatchServices services) {
        var watch = new PullWatch(pullId, services);
        _ = Task.Run(() => watch.RunAsync(watch._stopping.Token));
        return watch;
    }

    /// <inheritdoc/>
    public void Dispose() {
        // 監視のタスクがトークンを使い終わるまで待たないので、CancellationTokenSource は破棄せずに取り消すだけにする。
        _stopping.Cancel();
    }

    /// <summary>監視先を決めて監視し、Head をチェックアウトしている作業ツリーが変わったら張り替える。止めるまで続ける。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>止めるまで完了しないタスク。</returns>
    private async Task RunAsync(CancellationToken cancellationToken) {
        try {
            while (!cancellationToken.IsCancellationRequested) {
                await WatchUntilWorkTreeMovesAsync(cancellationToken);
            }
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // 監視を外した。
        } catch (Exception exception) {
            ServerLog.Write(_services.AppDirectory, $"PR {_pullId} の監視を停止: {exception}");
        }
    }

    /// <summary>今の監視先で監視し、Head をチェックアウトしている作業ツリーが変わったら戻る。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>作業ツリーが変わったら完了するタスク。</returns>
    private async Task WatchUntilWorkTreeMovesAsync(CancellationToken cancellationToken) {
        var pull = await _services.PullService.GetAsync(_pullId, cancellationToken);
        var workTreeRoot = await FindWorkTreeRootAsync(pull.CommonDirectory, pull.Head, cancellationToken);
        var git = _services.GitFactory.Open(workTreeRoot ?? pull.CommonDirectory);

        using var moved = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var monitor = new ChangeMonitor(git, OnChanged, _services.TimeProvider);
        var subscriptions = new List<IDisposable>();
        try {
            if (workTreeRoot is not null) {
                subscriptions.Add(_services.Watcher.Start(workTreeRoot, monitor.Report));
            }
            if (workTreeRoot is null || !IsInside(pull.CommonDirectory, workTreeRoot)) {
                // 共通フォルダーの中のパスを、作業ツリーの中の .git フォルダーと同じ形にして判定に回す。
                subscriptions.Add(_services.Watcher.Start(pull.CommonDirectory, path => monitor.Report(path is null ? null : $".git/{path}")));
            }
            await monitor.RunAsync(moved.Token);
        } catch (OperationCanceledException) when (moved.IsCancellationRequested && !cancellationToken.IsCancellationRequested) {
            // 作業ツリーが変わったので張り替える。
        } finally {
            foreach (var subscription in subscriptions) {
                subscription.Dispose();
            }
        }

        // 差分に影響する変化を UI に通知し、参照の変化で作業ツリーが変わっていないか検証する。
        void OnChanged() {
            _services.Notifier.DiffChanged(_pullId);
            _ = CheckMovedAsync();
        }

        // Head をチェックアウトしている作業ツリーが変わっていれば、張り替えるために監視を止める。
        async Task CheckMovedAsync() {
            try {
                var current = await FindWorkTreeRootAsync(pull.CommonDirectory, pull.Head, moved.Token);
                if (!string.Equals(current, workTreeRoot, StringComparison.OrdinalIgnoreCase)) {
                    await moved.CancelAsync();
                }
            } catch (OperationCanceledException) {
                // 監視を外した、または張り替え中。
            } catch (ObjectDisposedException) {
                // 張り替えが終わった後に検証が終わった。
            }
        }
    }

    /// <summary>Head をチェックアウトしている作業ツリーを探す。</summary>
    /// <param name="commonDirectory">リポジトリの共通フォルダー。</param>
    /// <param name="head">Head のブランチ名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>作業ツリーのルート。どこでもチェックアウトしていなければ <see langword="null"/>。</returns>
    /// <exception cref="ReviewException">リポジトリが見つからないとき。</exception>
    private async Task<string?> FindWorkTreeRootAsync(string commonDirectory, string head, CancellationToken cancellationToken) {
        var workTrees = await _services.Locator.ListWorkTreesAsync(commonDirectory, cancellationToken)
            ?? throw new ReviewException($"リポジトリが見つかりません（{commonDirectory}）。");
        return workTrees.SingleOrDefault(tree => string.Equals(tree.Branch, head, StringComparison.Ordinal))?.Root;
    }

    /// <summary>パスがフォルダーの中にあるか判定する。</summary>
    /// <param name="path">判定するパス。</param>
    /// <param name="directory">フォルダー。</param>
    /// <returns>中にあれば <see langword="true"/>。</returns>
    private static bool IsInside(string path, string directory) {
        var prefix = directory.EndsWith(Path.DirectorySeparatorChar) ? directory : $"{directory}{Path.DirectorySeparatorChar}";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>サーバーのログファイルへの書き込み。</summary>
public static class ServerLog {
    /// <summary>起動の失敗や、監視の停止を記録するログファイル名。</summary>
    public const string FileName = "server.log";

    /// <summary>ログを1件書く。書けなくてもサーバーは止めない。</summary>
    /// <param name="directory">ログを書くフォルダー。</param>
    /// <param name="message">内容。</param>
    public static void Write(AppDirectory directory, string message) {
        try {
            File.AppendAllText(directory.GetFilePath(FileName), $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}");
        } catch (IOException) {
            // ログを書けないだけなので無視する。
        } catch (UnauthorizedAccessException) {
            // ログを書けないだけなので無視する。
        }
    }
}
