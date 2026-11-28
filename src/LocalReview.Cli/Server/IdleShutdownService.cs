namespace LocalReview.Cli.Server;

/// <summary>アイドル状態が続いたらサーバーを終了する。</summary>
/// <param name="activity">アクティビティトラッカー。</param>
/// <param name="lifetime">アプリケーションのライフタイム。</param>
public sealed class IdleShutdownService(ActivityTracker activity, IHostApplicationLifetime lifetime) : BackgroundService {
    /// <summary>シャットダウンまでのアイドル時間。</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);

    /// <summary>検証する間隔。</summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>アクティビティトラッカー。</summary>
    private readonly ActivityTracker _activity = activity;

    /// <summary>アプリケーションのライフタイム。</summary>
    private readonly IHostApplicationLifetime _lifetime = lifetime;

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        using var timer = new PeriodicTimer(CheckInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken)) {
            if (_activity.IdleTime >= IdleLimit) {
                _lifetime.StopApplication();
                return;
            }
        }
    }
}
