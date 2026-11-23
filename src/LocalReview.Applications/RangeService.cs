using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>解決済みの範囲。UI に出す情報と、差分を取得するための SHA を持つ。</summary>
/// <param name="CompareBranch">Compare（現在のブランチ）の名前。detached HEAD なら <see langword="null"/>。</param>
/// <param name="BaseBranch">Base のブランチ名。デフォルトブランチが見つからないときは <see langword="null"/> で、このとき merge-base は HEAD になる。</param>
/// <param name="MergeBase">merge-base のコミット。</param>
/// <param name="Line">現在のブランチのコミット列。新しい順に並び、merge-base は含めない。</param>
/// <param name="IsLineTruncated">コミット列が長いため古い側を省いたなら <see langword="true"/>。</param>
/// <param name="Selection">解決に使った選択。Base がデフォルトブランチなら <see cref="ReviewSelection.BaseBranch"/> は <see langword="null"/>。</param>
/// <param name="FromSha">範囲の始まりのコミット SHA。</param>
/// <param name="ToSha">範囲の終わりのコミット SHA。作業ツリーの状態なら <see langword="null"/>。</param>
public sealed record ResolvedRange(
    string? CompareBranch,
    string? BaseBranch,
    LineCommit MergeBase,
    IReadOnlyList<LineCommit> Line,
    bool IsLineTruncated,
    ReviewSelection Selection,
    string FromSha,
    string? ToSha);

/// <summary>範囲セレクターの選択を扱う。Compare は常に現在のブランチで、選択はブランチごとに保存する。</summary>
/// <param name="repository">対象の git リポジトリ。</param>
/// <param name="store">選択のストア。</param>
public sealed class RangeService(IGitRepository repository, IReviewStateStore store) {
    /// <summary>detached HEAD のときに選択を保存するキー。</summary>
    public const string DetachedBranchKey = "(detached HEAD)";

    /// <summary>コミット列として取得するコミットの上限。</summary>
    public const int LineLimit = 200;

    /// <summary>対象の git リポジトリ。</summary>
    private readonly IGitRepository _repository = repository;

    /// <summary>選択のストア。</summary>
    private readonly IReviewStateStore _store = store;

    /// <summary>merge-base とコミット列のキャッシュに残す件数の上限。超えたら空にする。</summary>
    private const int LineCacheLimit = 32;

    /// <summary>
    /// 「HEAD のコミット」と「Base の先頭のコミット」の組ごとの merge-base とコミット列。
    /// コミットは書き換わらないので、組が同じなら結果も変わらない（ラベルのブランチ名やタグだけは古いまま残ることがある）。
    /// </summary>
    private readonly Dictionary<(string HeadSha, string BaseSha), LineInfo> _lineCache = [];

    /// <summary><see cref="_lineCache"/> のロック。</summary>
    private readonly Lock _lineCacheGate = new();

    /// <summary>Base の候補を近い順に取得する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>候補の一覧。</returns>
    public async Task<IReadOnlyList<BranchCandidate>> ListBaseCandidatesAsync(CancellationToken cancellationToken) {
        var (head, defaultBranch) = await ReadHeadAsync(cancellationToken);
        var candidates = await _repository.ListBranchCandidatesAsync(head.Branch, defaultBranch, cancellationToken);
        return BranchCandidateOrder.Sort(candidates);
    }

    /// <summary>
    /// 現在のブランチに保存されている選択を解決して返す。
    /// 保存された選択が使えなくなっていれば（ブランチの削除や rebase など）、使えない部分をデフォルトに戻して解決する。
    /// </summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みの範囲。</returns>
    public async Task<ResolvedRange> GetCurrentAsync(CancellationToken cancellationToken) {
        var (head, defaultBranch) = await ReadHeadAsync(cancellationToken);
        var selection = await _store.LoadSelectionAsync(BranchKey(head), cancellationToken) ?? ReviewSelection.Default;
        if (!selection.HasValidKinds()) {
            selection = ReviewSelection.Default;
        }
        try {
            return await ResolveAsync(head, defaultBranch, selection, strict: false, cancellationToken);
        } catch (ReviewException) when (selection.BaseBranch is not null) {
            return await ResolveAsync(head, defaultBranch, ReviewSelection.Default, strict: false, cancellationToken);
        }
    }

    /// <summary>選択を変更し、現在のブランチの選択として保存する。</summary>
    /// <param name="selection">新しい選択。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みの範囲。</returns>
    /// <exception cref="ReviewException">選択が不正なとき。</exception>
    public async Task<ResolvedRange> ChangeAsync(ReviewSelection selection, CancellationToken cancellationToken) {
        if (!selection.HasValidKinds()) {
            throw new ReviewException("範囲の始まりに「作業中の変更」、終わりに「分岐点」は選べません。");
        }
        var (head, defaultBranch) = await ReadHeadAsync(cancellationToken);
        var resolved = await ResolveAsync(head, defaultBranch, selection, strict: true, cancellationToken);
        await _store.SaveSelectionAsync(BranchKey(head), resolved.Selection, cancellationToken);
        return resolved;
    }

    /// <summary>現在のブランチの選択をデフォルトに戻す。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みのデフォルトの範囲。</returns>
    public Task<ResolvedRange> ResetAsync(CancellationToken cancellationToken) {
        return ChangeAsync(ReviewSelection.Default, cancellationToken);
    }

    /// <summary>HEAD の状態とデフォルトブランチを並列に取得する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>HEAD の状態とデフォルトブランチ名。</returns>
    /// <exception cref="ReviewException">コミットがまだないとき。</exception>
    private async Task<(HeadState Head, string? DefaultBranch)> ReadHeadAsync(CancellationToken cancellationToken) {
        var headTask = _repository.GetHeadAsync(cancellationToken);
        var defaultBranchTask = _repository.FindDefaultBranchAsync(cancellationToken);
        var head = await headTask
            ?? throw new ReviewException("コミットがまだありません。最初のコミットをしてから開いてください。");
        return (head, await defaultBranchTask);
    }

    /// <summary>選択を保存するキー（現在のブランチ名）を算出する。</summary>
    /// <param name="head">HEAD の状態。</param>
    /// <returns>ブランチ名。detached HEAD なら <see cref="DetachedBranchKey"/>。</returns>
    private static string BranchKey(HeadState head) {
        return head.Branch ?? DetachedBranchKey;
    }

    /// <summary>選択を解決する。</summary>
    /// <param name="head">HEAD の状態。</param>
    /// <param name="defaultBranch">デフォルトブランチ名。</param>
    /// <param name="selection">解決する選択。</param>
    /// <param name="strict"><see langword="true"/> ならコミット列上にないポイントや前後が逆の範囲をエラーにする。<see langword="false"/> ならデフォルトに戻す。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みの範囲。</returns>
    /// <exception cref="ReviewException">ブランチが見つからない、または <paramref name="strict"/> で範囲が不正なとき。</exception>
    private async Task<ResolvedRange> ResolveAsync(
        HeadState head, string? defaultBranch, ReviewSelection selection, bool strict, CancellationToken cancellationToken) {
        var baseBranch = selection.BaseBranch ?? defaultBranch;
        var baseSha = head.Sha;
        if (baseBranch is not null) {
            baseSha = await _repository.ResolveCommitAsync(baseBranch, cancellationToken)
                ?? throw new ReviewException($"ブランチ「{baseBranch}」が見つかりません。");
        }
        var (mergeBase, line, isTruncated) = await GetLineAsync(head.Sha, baseSha, baseBranch, cancellationToken);
        var mergeBaseSha = mergeBase.Sha;

        var from = selection.From;
        var to = selection.To;
        var fromPosition = FindPosition(from, mergeBaseSha, line);
        var toPosition = FindPosition(to, mergeBaseSha, line);
        if (strict) {
            if (fromPosition is null || toPosition is null) {
                throw new ReviewException("選んだコミットが現在のブランチの線の上にありません。");
            }
            if (fromPosition >= toPosition) {
                throw new ReviewException("範囲の始まりには、終わりより古い地点を選んでください。");
            }
        } else {
            if (fromPosition is null) {
                (from, fromPosition) = (RangePoint.MergeBase, 0);
            }
            if (toPosition is null) {
                (to, toPosition) = (RangePoint.WorkingTree, line.Count + 1);
            }
            if (fromPosition >= toPosition) {
                (from, to) = (RangePoint.MergeBase, RangePoint.WorkingTree);
            }
        }

        var isDefaultBase = selection.BaseBranch is null;
        var normalized = new ReviewSelection(isDefaultBase ? null : baseBranch, from, to);
        var fromSha = from.Kind == RangePointKind.MergeBase ? mergeBaseSha : from.Sha!;
        var toSha = to.Kind == RangePointKind.WorkingTree ? null : to.Sha;
        return new ResolvedRange(head.Branch, baseBranch, mergeBase, line, isTruncated, normalized, fromSha, toSha);
    }

    /// <summary>merge-base とコミット列を算出する。同じコミットの組で算出したことがあればキャッシュを使う。</summary>
    /// <param name="headSha">HEAD のコミット SHA。</param>
    /// <param name="baseSha">Base の先頭のコミット SHA。</param>
    /// <param name="baseBranch">Base のブランチ名（エラーメッセージ用）。<see langword="null"/> なら HEAD を merge-base にする。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>merge-base とコミット列。</returns>
    /// <exception cref="ReviewException">共通の履歴がないとき。</exception>
    private async Task<LineInfo> GetLineAsync(string headSha, string baseSha, string? baseBranch, CancellationToken cancellationToken) {
        lock (_lineCacheGate) {
            if (_lineCache.TryGetValue((headSha, baseSha), out var cached)) {
                return cached;
            }
        }

        var mergeBaseSha = baseBranch is null
            ? headSha
            : await _repository.FindMergeBaseAsync(headSha, baseSha, cancellationToken)
                ?? throw new ReviewException($"ブランチ「{baseBranch}」とは共通の履歴がありません。");
        var lineTask = _repository.ListLineAsync(mergeBaseSha, LineLimit + 1, cancellationToken);
        var mergeBaseTask = _repository.GetCommitAsync(mergeBaseSha, cancellationToken);
        var line = await lineTask;
        var isTruncated = line.Count > LineLimit;
        var info = new LineInfo(await mergeBaseTask, isTruncated ? line.Take(LineLimit).ToList() : line, isTruncated);

        lock (_lineCacheGate) {
            if (_lineCache.Count >= LineCacheLimit) {
                _lineCache.Clear();
            }
            _lineCache[(headSha, baseSha)] = info;
        }
        return info;
    }

    /// <summary>merge-base とコミット列。</summary>
    /// <param name="MergeBase">merge-base のコミット。</param>
    /// <param name="Line">コミット列（新しい順、merge-base は含めない）。</param>
    /// <param name="IsTruncated">古い側を省いたなら <see langword="true"/>。</param>
    private sealed record LineInfo(LineCommit MergeBase, IReadOnlyList<LineCommit> Line, bool IsTruncated);

    /// <summary>
    /// ポイントがコミット列上のどこにあるかを算出する。merge-base を 0、コミット列のコミットを古い順に 1 から、作業ツリーの状態を最後とする。
    /// </summary>
    /// <param name="point">ポイント。</param>
    /// <param name="mergeBaseSha">merge-base のコミット SHA。</param>
    /// <param name="line">コミット列（新しい順）。</param>
    /// <returns>位置。コミット列上になければ <see langword="null"/>。</returns>
    private static int? FindPosition(RangePoint point, string mergeBaseSha, IReadOnlyList<LineCommit> line) {
        switch (point.Kind) {
            case RangePointKind.MergeBase:
                return 0;
            case RangePointKind.WorkingTree:
                return line.Count + 1;
            default:
                if (string.Equals(point.Sha, mergeBaseSha, StringComparison.Ordinal)) {
                    return 0;
                }
                for (var i = 0; i < line.Count; i++) {
                    if (string.Equals(line[i].Sha, point.Sha, StringComparison.Ordinal)) {
                        return line.Count - i;
                    }
                }
                return null;
        }
    }
}
