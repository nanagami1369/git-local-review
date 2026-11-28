using LocalReview.Applications;
using LocalReview.Infrastructure.IO;

namespace LocalReview.Cli.Server;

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
        var workTreeRoot = await _services.Locator.FindCheckoutAsync(pull.CommonDirectory, pull.Head, cancellationToken);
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
                var current = await _services.Locator.FindCheckoutAsync(pull.CommonDirectory, pull.Head, moved.Token);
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

    /// <summary>パスがフォルダーの中にあるか判定する。</summary>
    /// <param name="path">判定するパス。</param>
    /// <param name="directory">フォルダー。</param>
    /// <returns>中にあれば <see langword="true"/>。</returns>
    private static bool IsInside(string path, string directory) {
        var prefix = directory.EndsWith(Path.DirectorySeparatorChar) ? directory : $"{directory}{Path.DirectorySeparatorChar}";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
