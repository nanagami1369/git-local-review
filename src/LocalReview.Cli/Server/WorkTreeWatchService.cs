using LocalReview.Applications;
using LocalReview.Infrastructure.IO;

namespace LocalReview.Cli.Server;

/// <summary>
/// 作業ツリーを監視し、差分が変わったら UI に通知する。
/// 監視が失敗しても、UI の「再読み込み」とタブに戻ったときの読み込み直しで最新にできるので、サーバーは止めずにログに残す。
/// </summary>
/// <param name="watcher">作業ツリーの監視。</param>
/// <param name="monitor">変化の判定と通知。</param>
/// <param name="instanceDirectory">ログを書くインスタンスのフォルダー。</param>
public sealed class WorkTreeWatchService(IWorkTreeWatcher watcher, ChangeMonitor monitor, InstanceDirectory instanceDirectory) : BackgroundService {
    /// <summary>作業ツリーの監視。</summary>
    private readonly IWorkTreeWatcher _watcher = watcher;

    /// <summary>変化の判定と通知。</summary>
    private readonly ChangeMonitor _monitor = monitor;

    /// <summary>ログを書くインスタンスのフォルダー。</summary>
    private readonly InstanceDirectory _instanceDirectory = instanceDirectory;

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            using var subscription = _watcher.Start(_monitor.Report);
            await _monitor.RunAsync(stoppingToken);
        } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
            // サーバーの終了。
        } catch (Exception exception) {
            // BackgroundService の例外はホストごと止めてしまうので、ここで握ってログに残す。
            var logPath = _instanceDirectory.GetFilePath(ServerHost.LogFileName);
            await File.AppendAllTextAsync(logPath, $"[{DateTimeOffset.Now:O}] 作業ツリーの監視を停止: {exception}{Environment.NewLine}", CancellationToken.None);
        }
    }
}
