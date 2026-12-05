using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>ステータスを付けた変更の一覧。UI 向けで、Claude 向けエンドポイントでは使わない。</summary>
/// <param name="Range">解決済みの範囲。</param>
/// <param name="Files">変更されたファイル。</param>
/// <param name="Statuses">パスをキーにした現在のステータス。</param>
public sealed record ReviewedChangeSet(
    ResolvedRange Range,
    IReadOnlyList<FileChange> Files,
    IReadOnlyDictionary<string, ReviewStatus> Statuses);

/// <summary>
/// ファイルごとのステータスを PR ごとに扱う。ステータスは「パスと内容の組」に付けるので、内容が変われば自動で未設定に戻る。
/// レビュー途中の仮の判断を Claude に渡さないため、この情報は UI 向けエンドポイントからだけ使う。
/// </summary>
/// <param name="pullService">PR サービス。</param>
/// <param name="diffService">差分取得サービス。</param>
/// <param name="store">ステータスと、最後に開いたファイルのストア。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class ReviewStatusService(PullService pullService, DiffService diffService, IReviewStateStore store, TimeProvider timeProvider) {
    /// <summary>PR サービス。</summary>
    private readonly PullService _pullService = pullService;

    /// <summary>差分取得サービス。</summary>
    private readonly DiffService _diffService = diffService;

    /// <summary>ステータスと、最後に開いたファイルのストア。</summary>
    private readonly IReviewStateStore _store = store;

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>PR の今の範囲の変更の一覧を、ステータス付きで取得する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ステータス付きの変更の一覧。</returns>
    public async Task<ReviewedChangeSet> GetChangesAsync(string pullId, CancellationToken cancellationToken) {
        var pull = await _pullService.GetAsync(pullId, cancellationToken);
        return await AttachStatusesAsync(pullId, await _diffService.GetChangesAsync(pull, cancellationToken), cancellationToken);
    }

    /// <summary>PR の今の範囲で1ファイルの差分を取得する。開いたファイルとして記録し、サーバーの再起動後に同じファイルから再開できるようにする。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サイドバイサイドの差分。</returns>
    public async Task<FileView> GetFileAsync(string pullId, string path, CancellationToken cancellationToken) {
        var pull = await _pullService.GetAsync(pullId, cancellationToken);
        var file = await _diffService.GetFileAsync(pull, path, cancellationToken);
        await _store.SaveLastFileAsync(pullId, path, cancellationToken);
        return file;
    }

    /// <summary>変更の一覧に現在のステータスを付ける。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="changes">変更の一覧。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ステータス付きの変更の一覧。</returns>
    private async Task<ReviewedChangeSet> AttachStatusesAsync(string pullId, ChangeSet changes, CancellationToken cancellationToken) {
        var marks = await _store.LoadMarksAsync(pullId, cancellationToken);
        var statuses = changes.Files.ToDictionary(
            file => file.Path,
            file => ReviewMarks.Find(marks, file),
            StringComparer.Ordinal);
        return new ReviewedChangeSet(changes.Range, changes.Files, statuses);
    }

    /// <summary>
    /// 画面で見ていたファイルの内容に、ステータスを付ける。内容の ID は画面が一覧から受け取ったものを使う。
    /// 押した瞬間の内容を git から求め直さないのは、見ている間に Claude が書き換えたとき、見ていない内容に付けないため（git の呼び出しも省ける）。
    /// </summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="contentId">画面で見ていた内容の ID。</param>
    /// <param name="status">付けるステータス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>付けた後のステータス付きの変更の一覧。</returns>
    /// <exception cref="PullArchivedException">PR がアーカイブ済みのとき。</exception>
    /// <exception cref="ReviewException">ファイルが範囲内の変更に含まれない、または内容の ID がないとき。</exception>
    public async Task<ReviewedChangeSet> SetStatusAsync(string pullId, string path, string? contentId, ReviewStatus status, CancellationToken cancellationToken) {
        if (string.IsNullOrEmpty(contentId)) {
            throw new ReviewException($"「{path}」の内容を特定できないため、ステータスを付けられません。");
        }
        var pull = await _pullService.GetEditableAsync(pullId, cancellationToken);
        var changes = await _diffService.GetLastChangesAsync(pull, cancellationToken);
        if (DiffService.FindFile(changes, path) is null) {
            // 最後に取得した一覧の後にファイルが増えた場合に備えて、取得し直してから判断する。
            changes = await _diffService.GetChangesAsync(pull, cancellationToken);
            if (DiffService.FindFile(changes, path) is null) {
                throw new ReviewException($"「{path}」はこの範囲の変更に含まれていません。");
            }
        }
        await _store.SaveMarkAsync(pullId, new ReviewMark(path, contentId, status, _timeProvider.GetUtcNow()), cancellationToken);
        return await AttachStatusesAsync(pullId, changes, cancellationToken);
    }
}
