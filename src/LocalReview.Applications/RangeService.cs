using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>解決済みの範囲。UI に出す情報と、差分を取得するための SHA を持つ。</summary>
/// <param name="Base">Base のブランチ名。</param>
/// <param name="Head">Head のブランチ名。</param>
/// <param name="MergeBase">merge-base のコミット。</param>
/// <param name="Line">Head のコミット列。新しい順に並び、merge-base は含めない。</param>
/// <param name="IsLineTruncated">コミット列が長いため古い側を省いたなら <see langword="true"/>。</param>
/// <param name="PreviousHeads">以前の Head。rebase や force push で今のコミット列から外れた、記録済みの Head。新しい順。</param>
/// <param name="WorkTreeRoot">Head をチェックアウトしている作業ツリーのルート。どこでもチェックアウトしていなければ <see langword="null"/>。</param>
/// <param name="Selection">解決に使った選択。</param>
/// <param name="FromSha">範囲の始まりのコミット SHA。</param>
/// <param name="ToSha">範囲の終わりのコミット SHA。作業ツリーの状態なら <see langword="null"/>。</param>
/// <param name="GitDirectory">差分を取得するときに git を実行するフォルダー。</param>
public sealed record ResolvedRange(
    string Base,
    string Head,
    LineCommit MergeBase,
    IReadOnlyList<LineCommit> Line,
    bool IsLineTruncated,
    IReadOnlyList<PreviousHead> PreviousHeads,
    string? WorkTreeRoot,
    ReviewSelection Selection,
    string FromSha,
    string? ToSha,
    [property: System.Text.Json.Serialization.JsonIgnore] string GitDirectory);

/// <summary>PR の範囲セレクターの選択を扱う。選択は PR ごとに保存する。</summary>
/// <param name="locator">リポジトリの探索。</param>
/// <param name="gitFactory">git の操作を作るファクトリー。</param>
/// <param name="pullService">PR サービス。選択と Head の記録の保存に使う。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class RangeService(IRepositoryLocator locator, IGitRepositoryFactory gitFactory, PullService pullService, TimeProvider timeProvider) {
    /// <summary>TimeProvider。Head を記録した日時に使う。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>
    /// 「リポジトリ、記録した Head、今の Head」の組ごとの、以前の Head の判定結果。今の Head の祖先なら <see langword="null"/>。
    /// コミットは書き換わらないので、組が同じなら結果も変わらない（gc でコミットが消えた場合だけは古いまま残る）。
    /// </summary>
    private readonly Dictionary<(string RepositoryKey, string RecordedSha, string HeadSha), PreviousHead?> _previousHeadCache = [];

    /// <summary><see cref="_previousHeadCache"/> のロック。</summary>
    private readonly Lock _previousHeadCacheGate = new();

    /// <summary>コミット列として取得するコミットの上限。</summary>
    public const int LineLimit = 200;

    /// <summary>merge-base とコミット列のキャッシュに残す件数の上限。超えたら空にする。</summary>
    private const int LineCacheLimit = 64;

    /// <summary>リポジトリの探索。</summary>
    private readonly IRepositoryLocator _locator = locator;

    /// <summary>git の操作を作るファクトリー。</summary>
    private readonly IGitRepositoryFactory _gitFactory = gitFactory;

    /// <summary>PR サービス。</summary>
    private readonly PullService _pullService = pullService;

    /// <summary>
    /// 「リポジトリ、Head のコミット、Base の先頭のコミット」の組ごとの merge-base とコミット列。
    /// コミットは書き換わらないので、組が同じなら結果も変わらない（ラベルのブランチ名やタグだけは古いまま残ることがある）。
    /// </summary>
    private readonly Dictionary<(string RepositoryKey, string HeadSha, string BaseSha), LineInfo> _lineCache = [];

    /// <summary><see cref="_lineCache"/> のロック。</summary>
    private readonly Lock _lineCacheGate = new();

    /// <summary>
    /// PR に保存されている選択を解決して返す。
    /// 保存された選択が使えなくなっていれば（rebase など）、使えない部分をデフォルトに戻して解決する。
    /// </summary>
    /// <param name="pull">PR。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みの範囲。</returns>
    /// <exception cref="ReviewException">リポジトリやブランチが見つからないとき。</exception>
    public Task<ResolvedRange> GetCurrentAsync(PullRequest pull, CancellationToken cancellationToken) {
        var selection = pull.Selection is { } saved && saved.HasValidKinds() ? saved : ReviewSelection.Default;
        return ResolveAsync(pull, selection, strict: false, cancellationToken);
    }

    /// <summary>PR のデフォルトの範囲（分岐点 → 最新）を解決する。UI で選んでいる範囲には左右されない。</summary>
    /// <param name="pull">PR。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みの範囲。</returns>
    /// <exception cref="ReviewException">リポジトリやブランチが見つからないとき。</exception>
    public Task<ResolvedRange> GetDefaultAsync(PullRequest pull, CancellationToken cancellationToken) {
        return ResolveAsync(pull, ReviewSelection.Default, strict: false, cancellationToken);
    }

    /// <summary>選択を変更し、PR の選択として保存する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="selection">新しい選択。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みの範囲。</returns>
    /// <exception cref="ReviewException">選択が不正なとき。</exception>
    public async Task<ResolvedRange> ChangeAsync(string pullId, ReviewSelection selection, CancellationToken cancellationToken) {
        if (!selection.HasValidKinds()) {
            throw new ReviewException("範囲の始まりに「最新」、終わりに「分岐点」は選べません。");
        }
        var pull = await _pullService.GetAsync(pullId, cancellationToken);
        var resolved = await ResolveAsync(pull, selection, strict: true, cancellationToken);
        await _pullService.SaveSelectionAsync(pullId, resolved.Selection, cancellationToken);
        return resolved;
    }

    /// <summary>PR の選択をデフォルトに戻す。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みのデフォルトの範囲。</returns>
    public Task<ResolvedRange> ResetAsync(string pullId, CancellationToken cancellationToken) {
        return ChangeAsync(pullId, ReviewSelection.Default, cancellationToken);
    }

    /// <summary>選択を解決する。</summary>
    /// <param name="pull">PR。</param>
    /// <param name="selection">解決する選択。</param>
    /// <param name="strict"><see langword="true"/> ならコミット列上にないポイントや前後が逆の範囲をエラーにする。<see langword="false"/> ならデフォルトに戻す。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>解決済みの範囲。</returns>
    /// <exception cref="ReviewException">リポジトリやブランチが見つからない、または <paramref name="strict"/> で範囲が不正なとき。</exception>
    private async Task<ResolvedRange> ResolveAsync(PullRequest pull, ReviewSelection selection, bool strict, CancellationToken cancellationToken) {
        var workTrees = await _locator.ListWorkTreesAsync(pull.CommonDirectory, cancellationToken)
            ?? throw new ReviewException($"リポジトリが見つかりません（{pull.CommonDirectory}）。移動または削除された可能性があります。");
        var workTreeRoot = workTrees.SingleOrDefault(tree => string.Equals(tree.Branch, pull.Head, StringComparison.Ordinal))?.Root;
        var gitDirectory = workTreeRoot ?? pull.CommonDirectory;
        var git = _gitFactory.Open(gitDirectory);

        var headTask = PullService.ResolveLocalBranchAsync(git, pull.Head, cancellationToken);
        var baseTask = PullService.ResolveBaseBranchAsync(git, pull.Base, cancellationToken);
        var headSha = await headTask ?? throw new ReviewException($"Head のブランチ「{pull.Head}」が見つかりません。");
        var baseSha = await baseTask ?? throw new ReviewException($"Base のブランチ「{pull.Base}」が見つかりません。");
        var (mergeBase, line, isTruncated) = await GetLineAsync(git, pull, headSha, baseSha, cancellationToken);
        var mergeBaseSha = mergeBase.Sha;
        // サーバーが見た Head を記録する。前回と同じなら記録しない（ファイルにも書かない）。
        if (!string.Equals(pull.HeadRecords?.LastOrDefault()?.Sha, headSha, StringComparison.Ordinal)) {
            pull = await _pullService.RecordHeadAsync(pull.Id, new HeadRecord(headSha, mergeBaseSha, _timeProvider.GetUtcNow()), cancellationToken);
        }
        var previousHeads = await FindPreviousHeadsAsync(git, pull, headSha, mergeBaseSha, line, cancellationToken);
        var from = selection.From;
        var to = selection.To;
        if (from.Kind == RangePointKind.PreviousHead) {
            previousHeads = await ConfirmPreviousHeadAsync(git, pull, headSha, from.Sha!, previousHeads, cancellationToken);
        }

        var fromPosition = FindPosition(from, mergeBaseSha, line, previousHeads);
        var toPosition = FindPosition(to, mergeBaseSha, line, previousHeads);
        if (strict) {
            if (from.Kind == RangePointKind.PreviousHead && fromPosition is null) {
                throw new ReviewException($"以前の Head {from.Sha![..Math.Min(7, from.Sha!.Length)]} のコミットは取得できません（gc された可能性があります）。");
            }
            if (fromPosition is null || toPosition is null) {
                throw new ReviewException("選んだコミットが Head のコミット列の上にありません。");
            }
            if (fromPosition >= toPosition) {
                throw new ReviewException("範囲の始まりには、終わりより古い地点を選んでください。");
            }
        } else {
            if (fromPosition is null) {
                (from, fromPosition) = (RangePoint.MergeBase, 0);
            }
            if (toPosition is null) {
                (to, toPosition) = (RangePoint.Latest, line.Count + 1);
            }
            if (fromPosition >= toPosition) {
                (from, to) = (RangePoint.MergeBase, RangePoint.Latest);
            }
        }

        var fromSha = from.Kind == RangePointKind.MergeBase ? mergeBaseSha : from.Sha!;
        // 最新は、作業ツリーがあれば未コミットの変更を含む状態、なければ Head のコミット。
        var toSha = to.Kind != RangePointKind.Latest ? to.Sha
            : workTreeRoot is null ? headSha
            : null;
        return new ResolvedRange(
            pull.Base, pull.Head, mergeBase, line, isTruncated, previousHeads, workTreeRoot, new ReviewSelection(from, to), fromSha, toSha, gitDirectory);
    }

    /// <summary>merge-base とコミット列を算出する。同じコミットの組で算出したことがあればキャッシュを使う。</summary>
    /// <param name="git">git の操作。</param>
    /// <param name="pull">PR。</param>
    /// <param name="headSha">Head のコミット SHA。</param>
    /// <param name="baseSha">Base の先頭のコミット SHA。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>merge-base とコミット列。</returns>
    /// <exception cref="ReviewException">共通の履歴がないとき。</exception>
    private async Task<LineInfo> GetLineAsync(IGitRepository git, PullRequest pull, string headSha, string baseSha, CancellationToken cancellationToken) {
        var key = (pull.RepositoryKey, headSha, baseSha);
        lock (_lineCacheGate) {
            if (_lineCache.TryGetValue(key, out var cached)) {
                return cached;
            }
        }

        var mergeBaseSha = await git.FindMergeBaseAsync(headSha, baseSha, cancellationToken)
            ?? throw new ReviewException($"Base のブランチ「{pull.Base}」と Head のブランチ「{pull.Head}」には共通の履歴がありません。");
        var lineTask = git.ListLineAsync(mergeBaseSha, headSha, LineLimit + 1, cancellationToken);
        var mergeBaseTask = git.GetCommitAsync(mergeBaseSha, cancellationToken);
        var line = await lineTask;
        var isTruncated = line.Count > LineLimit;
        var info = new LineInfo(await mergeBaseTask, isTruncated ? line.Take(LineLimit).ToList() : line, isTruncated);

        lock (_lineCacheGate) {
            if (_lineCache.Count >= LineCacheLimit) {
                _lineCache.Clear();
            }
            _lineCache[key] = info;
        }
        return info;
    }

    /// <summary>merge-base とコミット列。</summary>
    /// <param name="MergeBase">merge-base のコミット。</param>
    /// <param name="Line">コミット列（新しい順、merge-base は含めない）。</param>
    /// <param name="IsTruncated">古い側を省いたなら <see langword="true"/>。</param>
    private sealed record LineInfo(LineCommit MergeBase, IReadOnlyList<LineCommit> Line, bool IsTruncated);

    /// <summary>
    /// 記録した Head のうち、今の Head の祖先でなくなったもの（rebase や force push で外れたもの）を以前の Head として集める。
    /// コミット列にある記録は祖先なので git を呼ばずに除く。
    /// </summary>
    /// <param name="git">git の操作。</param>
    /// <param name="pull">PR。</param>
    /// <param name="headSha">今の Head のコミット SHA。</param>
    /// <param name="mergeBaseSha">merge-base のコミット SHA。</param>
    /// <param name="line">コミット列（新しい順）。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>以前の Head。記録の新しい順。</returns>
    private async Task<IReadOnlyList<PreviousHead>> FindPreviousHeadsAsync(
        IGitRepository git, PullRequest pull, string headSha, string mergeBaseSha, IReadOnlyList<LineCommit> line, CancellationToken cancellationToken) {
        var onLine = line.Select(commit => commit.Sha).Append(mergeBaseSha).Append(headSha).ToHashSet(StringComparer.Ordinal);
        var candidates = (pull.HeadRecords ?? [])
            .Where(record => !onLine.Contains(record.Sha))
            .GroupBy(record => record.Sha, StringComparer.Ordinal)
            .Select(group => group.MaxBy(record => record.RecordedAt)!)
            .OrderByDescending(record => record.RecordedAt);
        var previousHeads = new List<PreviousHead>();
        foreach (var record in candidates) {
            var key = (pull.RepositoryKey, record.Sha, headSha);
            PreviousHead? previous;
            bool cached;
            lock (_previousHeadCacheGate) {
                cached = _previousHeadCache.TryGetValue(key, out previous);
            }
            if (!cached) {
                previous = await InspectPreviousHeadAsync(git, record.Sha, headSha, cancellationToken);
                lock (_previousHeadCacheGate) {
                    if (_previousHeadCache.Count >= LineCacheLimit * 4) {
                        _previousHeadCache.Clear();
                    }
                    _previousHeadCache[key] = previous;
                }
            }
            if (previous is not null) {
                previousHeads.Add(previous with { RecordedAt = record.RecordedAt });
            }
        }
        return previousHeads;
    }

    /// <summary>
    /// 範囲の始まりに選んだ以前の Head のコミットが、今も取得できるか確かめる。
    /// 以前の Head の判定はキャッシュしているので、サーバーの起動中に gc されたコミットを取得できるものとして扱ったままになる。
    /// 差分を取る直前に確かめ、取得できなければキャッシュを捨てて取得できないものとして扱う。
    /// </summary>
    /// <param name="git">git の操作。</param>
    /// <param name="pull">PR。</param>
    /// <param name="headSha">今の Head のコミット SHA。</param>
    /// <param name="selectedSha">選んだ以前の Head のコミット SHA。</param>
    /// <param name="previousHeads">以前の Head。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>以前の Head。選んだものが取得できなければ、それを取得できないものにした一覧。</returns>
    private async Task<IReadOnlyList<PreviousHead>> ConfirmPreviousHeadAsync(
        IGitRepository git, PullRequest pull, string headSha, string selectedSha, IReadOnlyList<PreviousHead> previousHeads, CancellationToken cancellationToken) {
        var selected = previousHeads.SingleOrDefault(previous => previous.IsAvailable && string.Equals(previous.Sha, selectedSha, StringComparison.Ordinal));
        if (selected is null || await git.ResolveCommitAsync(selectedSha, cancellationToken) is not null) {
            return previousHeads;
        }
        var unavailable = selected with { Subject = "", IsAvailable = false };
        lock (_previousHeadCacheGate) {
            _previousHeadCache[(pull.RepositoryKey, selectedSha, headSha)] = unavailable;
        }
        return previousHeads.Select(previous => ReferenceEquals(previous, selected) ? unavailable : previous).ToList();
    }

    /// <summary>記録した Head が以前の Head（今の Head の祖先でない）か調べ、表示する情報を集める。</summary>
    /// <param name="git">git の操作。</param>
    /// <param name="recordedSha">記録した Head のコミット SHA。</param>
    /// <param name="headSha">今の Head のコミット SHA。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>以前の Head。今の Head の祖先なら <see langword="null"/>。記録した日時は呼び出し側で入れる。</returns>
    private static async Task<PreviousHead?> InspectPreviousHeadAsync(IGitRepository git, string recordedSha, string headSha, CancellationToken cancellationToken) {
        // reflog から外れて gc されたコミットは取得できない。候補には残し、選べなくする。
        if (await git.ResolveCommitAsync(recordedSha, cancellationToken) is null) {
            return new PreviousHead(recordedSha, recordedSha[..Math.Min(7, recordedSha.Length)], "", DateTimeOffset.MinValue, false);
        }
        if (await git.IsAncestorAsync(recordedSha, headSha, cancellationToken)) {
            return null;
        }
        var commit = await git.GetCommitAsync(recordedSha, cancellationToken);
        return new PreviousHead(commit.Sha, commit.ShortSha, commit.Subject, DateTimeOffset.MinValue, true);
    }

    /// <summary>
    /// ポイントがコミット列上のどこにあるかを算出する。merge-base を 0、コミット列のコミットを古い順に 1 から、最新を最後とする。
    /// 以前の Head はどのポイントより前（-1）とする。範囲の始まりにだけ選べるので、終わりはどれでも選べる。
    /// </summary>
    /// <param name="point">ポイント。</param>
    /// <param name="mergeBaseSha">merge-base のコミット SHA。</param>
    /// <param name="line">コミット列（新しい順）。</param>
    /// <param name="previousHeads">以前の Head。</param>
    /// <returns>位置。コミット列上になく、取得できる以前の Head でもなければ <see langword="null"/>。</returns>
    private static int? FindPosition(RangePoint point, string mergeBaseSha, IReadOnlyList<LineCommit> line, IReadOnlyList<PreviousHead> previousHeads) {
        switch (point.Kind) {
            case RangePointKind.MergeBase:
                return 0;
            case RangePointKind.Latest:
                return line.Count + 1;
            case RangePointKind.PreviousHead:
                return previousHeads.Any(previous => previous.IsAvailable && string.Equals(previous.Sha, point.Sha, StringComparison.Ordinal)) ? -1 : null;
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

/// <summary>以前の Head。rebase や force push で今のコミット列から外れた、記録済みの Head。</summary>
/// <param name="Sha">コミット SHA。</param>
/// <param name="ShortSha">短縮した SHA。</param>
/// <param name="Subject">コミットメッセージの1行目。取得できなければ空。</param>
/// <param name="RecordedAt">最後に記録した日時。</param>
/// <param name="IsAvailable">コミットを取得できれば <see langword="true"/>。gc されていれば <see langword="false"/> で、範囲に選べない。</param>
public sealed record PreviousHead(string Sha, string ShortSha, string Subject, DateTimeOffset RecordedAt, bool IsAvailable);
