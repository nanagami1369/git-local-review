using System.Threading.Channels;

namespace LocalReview.Cli.Server;

/// <summary>UI や lr wait の接続状況を記録し、アイドル時間を計測する。</summary>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class ActivityTracker(TimeProvider timeProvider) {
    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>接続中の数。</summary>
    private int _connectionCount;

    /// <summary>最終アクティビティ時刻の UTC ティック数。</summary>
    private long _lastActiveTicks = timeProvider.GetUtcNow().UtcTicks;

    /// <summary>接続中の数。</summary>
    public int ConnectionCount => Volatile.Read(ref _connectionCount);

    /// <summary>アイドル時間。接続中は 0。</summary>
    public TimeSpan IdleTime => ConnectionCount > 0
        ? TimeSpan.Zero
        : _timeProvider.GetUtcNow() - new DateTimeOffset(Interlocked.Read(ref _lastActiveTicks), TimeSpan.Zero);

    /// <summary>アクティビティを記録する。</summary>
    public void Touch() {
        Interlocked.Exchange(ref _lastActiveTicks, _timeProvider.GetUtcNow().UtcTicks);
    }

    /// <summary>接続の開始を記録する。</summary>
    /// <returns>接続の終了時に破棄するオブジェクト。</returns>
    public IDisposable Connect() {
        Interlocked.Increment(ref _connectionCount);
        Touch();
        return new Connection(this);
    }

    /// <summary>接続の終了を記録する。</summary>
    private void Disconnect() {
        Touch();
        Interlocked.Decrement(ref _connectionCount);
    }

    /// <summary>1つの接続。破棄すると接続の終了を記録する。</summary>
    /// <param name="tracker">トラッカー。</param>
    private sealed class Connection(ActivityTracker tracker) : IDisposable {
        /// <summary>トラッカー。</summary>
        private readonly ActivityTracker _tracker = tracker;

        /// <summary>破棄済みなら 1。</summary>
        private int _disposed;

        /// <inheritdoc/>
        public void Dispose() {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) {
                _tracker.Disconnect();
            }
        }
    }
}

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

/// <summary>UI へ送るイベントを、接続中のすべての UI にブロードキャストする。</summary>
public sealed class EventHub {
    /// <summary>購読者一覧のロック。</summary>
    private readonly Lock _gate = new();

    /// <summary>接続中の UI ごとの送信キュー。</summary>
    private readonly List<Channel<ServerEvent>> _subscribers = [];

    /// <summary>イベントの購読を開始する。</summary>
    /// <returns>イベントのチャネル。購読を解除するときは <see cref="Unsubscribe"/> を呼ぶ。</returns>
    public Channel<ServerEvent> Subscribe() {
        var channel = Channel.CreateBounded<ServerEvent>(new BoundedChannelOptions(100) {
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        lock (_gate) {
            _subscribers.Add(channel);
        }
        return channel;
    }

    /// <summary>イベントの購読を解除する。</summary>
    /// <param name="channel">購読を解除するチャネル。</param>
    public void Unsubscribe(Channel<ServerEvent> channel) {
        lock (_gate) {
            _subscribers.Remove(channel);
        }
        channel.Writer.TryComplete();
    }

    /// <summary>イベントをブロードキャストする。</summary>
    /// <param name="serverEvent">ブロードキャストするイベント。</param>
    public void Publish(ServerEvent serverEvent) {
        lock (_gate) {
            foreach (var subscriber in _subscribers) {
                subscriber.Writer.TryWrite(serverEvent);
            }
        }
    }
}

/// <summary>UI へ送るイベント。</summary>
/// <param name="Name">イベント名。</param>
/// <param name="Data">イベントのデータ（JSON）。</param>
public sealed record ServerEvent(string Name, string Data);
