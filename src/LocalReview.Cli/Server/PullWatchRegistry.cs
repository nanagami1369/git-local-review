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
