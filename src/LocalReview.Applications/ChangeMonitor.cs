using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>
/// 作業ツリーの変更を UI に通知する。続けて起きた変更は1回の通知にまとめる。
/// .gitignore で除外されたファイル（ビルドの出力など）や、差分に影響しない git の内部ファイルの変更は通知しない。
/// </summary>
/// <param name="repository">除外の判定に使う git の操作。作業ツリーのルートで実行するもの。</param>
/// <param name="onChanged">差分に影響する変更があったときに呼ぶ処理。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class ChangeMonitor(IGitRepository repository, Action onChanged, TimeProvider timeProvider) {
    /// <summary>最初の変更から判定するまでに待つ時間。保存やビルドで続けて起きる変更をまとめるため。</summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>除外の判定に使う git の操作。</summary>
    private readonly IGitRepository _repository = repository;

    /// <summary>差分に影響する変更があったときに呼ぶ処理。</summary>
    private readonly Action _onChanged = onChanged;

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary><see cref="_pending"/>、<see cref="_overflowed"/>、<see cref="_signal"/> のロック。</summary>
    private readonly Lock _gate = new();

    /// <summary>まだ判定していない、変更されたパス。</summary>
    private HashSet<string> _pending = new(StringComparer.Ordinal);

    /// <summary>変更イベントを取りこぼしたなら <see langword="true"/>。</summary>
    private bool _overflowed;

    /// <summary>変更イベントが届いたときに完了させる TaskCompletionSource。判定のたびに再生成する。</summary>
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>変更を受け取る。<see cref="IDirectoryWatcher.Start"/> に渡す。</summary>
    /// <param name="path">変更されたパス。変更イベントを取りこぼしたときは <see langword="null"/>。</param>
    public void Report(string? path) {
        if (path is not null && WorkTreeChanges.Classify(path) == ChangedPathKind.Irrelevant) {
            return;
        }
        TaskCompletionSource signal;
        lock (_gate) {
            if (path is null) {
                _overflowed = true;
            } else {
                _pending.Add(path.Replace('\\', '/'));
            }
            signal = _signal;
        }
        signal.TrySetResult();
    }

    /// <summary>変更を待ち、差分に影響する変更なら通知する。キャンセルされるまで続ける。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>キャンセルされるまで完了しないタスク。</returns>
    public async Task RunAsync(CancellationToken cancellationToken) {
        while (true) {
            Task signal;
            lock (_gate) {
                signal = _signal.Task;
            }
            await signal.WaitAsync(cancellationToken);
            await Task.Delay(SettleDelay, _timeProvider, cancellationToken);

            HashSet<string> paths;
            bool overflowed;
            lock (_gate) {
                paths = _pending;
                overflowed = _overflowed;
                _pending = new HashSet<string>(StringComparer.Ordinal);
                _overflowed = false;
                _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            if (overflowed || await AffectsDiffAsync(paths, cancellationToken)) {
                _onChanged();
            }
        }
    }

    /// <summary>変更されたパスに、差分に影響するものがあるかを判定する。</summary>
    /// <param name="paths">変更されたパス。差分に影響しない git の内部ファイルは除いてある。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>影響するものがあれば <see langword="true"/>。判定できなかったときも <see langword="true"/>。</returns>
    private async Task<bool> AffectsDiffAsync(HashSet<string> paths, CancellationToken cancellationToken) {
        if (paths.Any(path => WorkTreeChanges.Classify(path) == ChangedPathKind.GitReference)) {
            return true;
        }
        try {
            var ignored = await _repository.FindIgnoredAsync(paths, cancellationToken);
            return paths.Any(path => !ignored.Contains(path));
        } catch (ReviewException) {
            // 通知しすぎても UI が再取得するだけなので、判定できなければ通知する側に倒す。
            return true;
        }
    }
}
