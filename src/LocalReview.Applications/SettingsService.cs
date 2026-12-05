using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>ユーザーごとの設定の取得と変更を扱う。</summary>
/// <param name="store">設定のストア。</param>
/// <param name="notifier">UI への通知。</param>
public sealed class SettingsService(IBookStore<AppSettings> store, IReviewNotifier notifier) {
    /// <summary>設定のストア。</summary>
    private readonly IBookStore<AppSettings> _store = store;

    /// <summary>UI への通知。</summary>
    private readonly IReviewNotifier _notifier = notifier;

    /// <summary>設定を取得する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>設定。</returns>
    public Task<AppSettings> GetAsync(CancellationToken cancellationToken) {
        return _store.LoadAsync(cancellationToken);
    }

    /// <summary>設定を保存し、開いている画面に知らせる。</summary>
    /// <param name="settings">保存する設定。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存した設定。</returns>
    public async Task<AppSettings> SaveAsync(AppSettings settings, CancellationToken cancellationToken) {
        var saved = await _store.UpdateAsync(_ => (settings, settings), cancellationToken);
        _notifier.SettingsChanged(saved);
        return saved;
    }
}
