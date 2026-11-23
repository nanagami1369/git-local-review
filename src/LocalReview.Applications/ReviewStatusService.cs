using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>ステータスを付けた変更の一覧。UI 向けで、Claude 向けエンドポイントでは使わない。</summary>
/// <param name="Range">解決済みの範囲。</param>
/// <param name="Files">変更されたファイル。</param>
/// <param name="Statuses">パスをキーにした現在のステータス。</param>
/// <param name="OpenThreads">パスをキーにした未解決のスレッドの数。スレッドのないファイルは含まない。</param>
public sealed record ReviewedChangeSet(
    ResolvedRange Range,
    IReadOnlyList<FileChange> Files,
    IReadOnlyDictionary<string, ReviewStatus> Statuses,
    IReadOnlyDictionary<string, int> OpenThreads);

/// <summary>
/// ファイルごとのステータスを PR ごとに扱う。ステータスは「パスと内容の組」に付けるので、内容が変われば自動で未設定に戻る。
/// レビュー途中の仮の判断を Claude に渡さないため、この情報は UI 向けエンドポイントからだけ使う。
/// </summary>
/// <param name="pullService">PR サービス。</param>
/// <param name="diffService">差分取得サービス。</param>
/// <param name="threadService">スレッドサービス。</param>
/// <param name="store">ステータスのストア。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class ReviewStatusService(
    PullService pullService, DiffService diffService, ThreadService threadService, IReviewStateStore store, TimeProvider timeProvider) {
    /// <summary>PR サービス。</summary>
    private readonly PullService _pullService = pullService;

    /// <summary>スレッドサービス。一覧に未解決のスレッドの数を添えるために使う。</summary>
    private readonly ThreadService _threadService = threadService;

    /// <summary>差分取得サービス。</summary>
    private readonly DiffService _diffService = diffService;

    /// <summary>ステータスのストア。</summary>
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

    /// <summary>変更の一覧に現在のステータスを付ける。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="changes">変更の一覧。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ステータス付きの変更の一覧。</returns>
    private async Task<ReviewedChangeSet> AttachStatusesAsync(string pullId, ChangeSet changes, CancellationToken cancellationToken) {
        var marksTask = _store.LoadMarksAsync(pullId, cancellationToken);
        var threadsTask = _threadService.CountOpenThreadsAsync(pullId, cancellationToken);
        var marks = await marksTask;
        var openThreads = await threadsTask;
        var statuses = changes.Files.ToDictionary(
            file => file.Path,
            file => ReviewMarks.Find(marks, file),
            StringComparer.Ordinal);
        var threadCounts = changes.Files
            .Where(file => openThreads.ContainsKey(file.Path))
            .ToDictionary(file => file.Path, file => openThreads[file.Path], StringComparer.Ordinal);
        return new ReviewedChangeSet(changes.Range, changes.Files, statuses, threadCounts);
    }

    /// <summary>PR の今の範囲で表示しているファイルの内容に、ステータスを付ける。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="status">付けるステータス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>付けた後のステータス付きの変更の一覧。</returns>
    /// <exception cref="PullArchivedException">PR がアーカイブ済みのとき。</exception>
    /// <exception cref="ReviewException">ファイルが範囲内の変更に含まれない、または内容を特定できないとき。</exception>
    public async Task<ReviewedChangeSet> SetStatusAsync(string pullId, string path, ReviewStatus status, CancellationToken cancellationToken) {
        var pull = await _pullService.GetActiveAsync(pullId, cancellationToken);
        var changes = await _diffService.GetChangesAsync(pull, cancellationToken);
        var change = DiffService.FindFile(changes, path)
            ?? throw new ReviewException($"「{path}」はこの範囲の変更に含まれていません。");
        if (change.ContentId is null) {
            throw new ReviewException($"「{path}」の内容を特定できないため、ステータスを付けられません。");
        }
        await _store.SaveMarkAsync(pullId, new ReviewMark(path, change.ContentId, status, _timeProvider.GetUtcNow()), cancellationToken);
        return await AttachStatusesAsync(pullId, changes, cancellationToken);
    }
}
