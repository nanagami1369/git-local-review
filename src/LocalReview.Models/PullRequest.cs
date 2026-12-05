namespace LocalReview.Models;

/// <summary>PR の状態。</summary>
public enum PullState {
    /// <summary>レビュー中。</summary>
    Active,

    /// <summary>ローカルのレビューを終え、レビューがリモート PR（GitHub などの PR）に移った。まだ終わっていないので読み取り専用にしない。</summary>
    Remote,

    /// <summary>アーカイブ済み。読み取り専用。</summary>
    Archived,
}

/// <summary><see cref="PullState"/> の判定。</summary>
public static class PullStateExtensions {
    /// <summary>まだ終わっていない（アーカイブ済みでない）状態か。同じ Head に置けるのは、この状態の PR 1つまで。</summary>
    /// <param name="state">PR の状態。</param>
    /// <returns>アクティブかリモート PR なら <see langword="true"/>。</returns>
    public static bool IsOpen(this PullState state) {
        return state != PullState.Archived;
    }
}

/// <summary>Claude Code が起票した PR。</summary>
/// <param name="Id">PR の ID（例: <c>p-7</c>）。</param>
/// <param name="RepositoryKey">リポジトリを識別するキー。<see cref="Models.RepositoryKey"/> で作る。</param>
/// <param name="CommonDirectory">リポジトリの共通フォルダー（<c>git rev-parse --git-common-dir</c>）の絶対パス。</param>
/// <param name="WorkTreeRoot">最後に起票した作業ツリーのルート。一覧でリポジトリの見出しに使う。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Body">Description（Markdown）。</param>
/// <param name="Base">Base のブランチ名。ローカルのブランチか、リモート追跡ブランチ（<c>origin/main</c> など）。</param>
/// <param name="Head">Head のブランチ名。ローカルのブランチ。起票後は変えられない。</param>
/// <param name="State">状態。</param>
/// <param name="CreatedAt">起票日時。</param>
/// <param name="UpdatedAt">最後に更新した日時。一覧の並び順に使う。</param>
/// <param name="Selection">範囲セレクターの選択。<see langword="null"/> ならデフォルト。</param>
/// <param name="StateChanges">状態の変化の履歴。古い順。<see langword="null"/> なら変化なし。</param>
/// <param name="HeadRecords">サーバーが見た Head のコミットの記録。古い順。<see langword="null"/> なら記録なし。</param>
public sealed record PullRequest(
    string Id,
    string RepositoryKey,
    string CommonDirectory,
    string WorkTreeRoot,
    string Title,
    string Body,
    string Base,
    string Head,
    PullState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ReviewSelection? Selection,
    IReadOnlyList<PullStateChange>? StateChanges = null,
    IReadOnlyList<HeadRecord>? HeadRecords = null);

/// <summary>サーバーが見た Head のコミット。rebase や force push で今のコミット列から外れたものが「以前の Head」になる。</summary>
/// <param name="Sha">Head のコミット SHA。</param>
/// <param name="MergeBase">そのときの Base との merge-base の SHA。</param>
/// <param name="RecordedAt">記録した日時。</param>
public sealed record HeadRecord(string Sha, string MergeBase, DateTimeOffset RecordedAt);

/// <summary>PR の状態を変えた人。</summary>
public enum Actor {
    /// <summary>レビュアー（人間）。</summary>
    Human,

    /// <summary>Claude Code。</summary>
    Agent,
}

/// <summary>PR の状態の変化。</summary>
/// <param name="State">変化した後の状態。</param>
/// <param name="ChangedBy">変えた人。</param>
/// <param name="ChangedAt">変えた日時。</param>
/// <param name="DeliveredToAgent">Claude に配信したなら <see langword="true"/>。Claude 自身の変化は最初から <see langword="true"/>。</param>
public sealed record PullStateChange(PullState State, Actor ChangedBy, DateTimeOffset ChangedAt, bool DeliveredToAgent);

/// <summary>Claude に配信する PR の状態の変化。</summary>
/// <param name="Pull">対象の PR。</param>
/// <param name="State">変化した後の状態。</param>
public sealed record PullStateEvent(PullRequest Pull, PullState State);

/// <summary>状態を変えた結果。</summary>
/// <param name="Pull">変えた後の PR。変えられなかったときは <see langword="null"/>。</param>
/// <param name="Duplicate">アーカイブから戻そうとした PR と同じ Head の、アーカイブ済みでない PR。あれば戻さない。</param>
public sealed record PullStateResult(PullRequest? Pull, PullRequest? Duplicate);

/// <summary>起票の内容。</summary>
/// <param name="RepositoryKey">リポジトリを識別するキー。</param>
/// <param name="CommonDirectory">リポジトリの共通フォルダーの絶対パス。</param>
/// <param name="WorkTreeRoot">起票した作業ツリーのルート。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Body">Description（Markdown）。</param>
/// <param name="Base">Base のブランチ名。</param>
/// <param name="Head">Head のブランチ名。</param>
public sealed record PullDraft(string RepositoryKey, string CommonDirectory, string WorkTreeRoot, string Title, string Body, string Base, string Head);

/// <summary>起票の結果。</summary>
/// <param name="Pull">起票した PR。重複で起票しなかったときは <see langword="null"/>。</param>
/// <param name="Duplicate">同じ Head の、アーカイブ済みでない PR。あれば起票しない。</param>
/// <param name="ArchivedSameHead">同じ Head のアーカイブ済みの PR。最も新しいもの。</param>
public sealed record PullCreation(PullRequest? Pull, PullRequest? Duplicate, PullRequest? ArchivedSameHead);

/// <summary>すべての PR と、最後に振った番号。PR の操作はここに集める。</summary>
/// <param name="LastPullNumber">最後に振った PR の番号。</param>
/// <param name="Pulls">PR。起票順。</param>
public sealed record PullBook(int LastPullNumber, IReadOnlyList<PullRequest> Pulls) {
    /// <summary>PR がない状態。</summary>
    public static PullBook Empty { get; } = new(0, []);

    /// <summary>ID が一致する PR を探す。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <returns>見つかった PR。なければ <see langword="null"/>。</returns>
    public PullRequest? Find(string pullId) {
        return Pulls.SingleOrDefault(pull => string.Equals(pull.Id, pullId, StringComparison.Ordinal));
    }

    /// <summary>
    /// PR を起票する。同じリポジトリで同じ Head のアーカイブ済みでない PR があれば起票せず、その PR を返す。
    /// </summary>
    /// <param name="draft">起票の内容。</param>
    /// <param name="now">現在日時。</param>
    /// <returns>更新後の一覧と、起票の結果。</returns>
    public (PullBook Book, PullCreation Result) Create(PullDraft draft, DateTimeOffset now) {
        var sameHead = Pulls
            .Where(pull => string.Equals(pull.RepositoryKey, draft.RepositoryKey, StringComparison.Ordinal)
                && string.Equals(pull.Head, draft.Head, StringComparison.Ordinal))
            .ToList();
        var duplicate = sameHead.SingleOrDefault(pull => pull.State.IsOpen());
        if (duplicate is not null) {
            return (this, new PullCreation(null, duplicate, null));
        }
        var archived = sameHead.Where(pull => pull.State == PullState.Archived).MaxBy(pull => pull.UpdatedAt);
        var number = LastPullNumber + 1;
        var created = new PullRequest(
            $"p-{number}", draft.RepositoryKey, draft.CommonDirectory, draft.WorkTreeRoot,
            draft.Title, draft.Body, draft.Base, draft.Head, PullState.Active, now, now, null);
        return (new PullBook(number, [.. Pulls, created]), new PullCreation(created, null, archived));
    }

    /// <summary>
    /// PR の状態を変える。すでにその状態なら何もしない。
    /// アーカイブから戻すとき、同じリポジトリで同じ Head のアーカイブ済みでない PR があれば戻さない（アーカイブ済みでない PR は Head ごとに1つまで）。
    /// ユーザーによる変化は、Claude に配信するまで未配信として残す。
    /// </summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="state">変えた後の状態。</param>
    /// <param name="changedBy">変える人。</param>
    /// <param name="now">現在日時。</param>
    /// <returns>更新後の一覧と、変えた結果。PR がなければ <see langword="null"/>。</returns>
    public (PullBook Book, PullStateResult Result)? ChangeState(string pullId, PullState state, Actor changedBy, DateTimeOffset now) {
        var current = Find(pullId);
        if (current is null) {
            return null;
        }
        if (current.State == state) {
            return (this, new PullStateResult(current, null));
        }
        if (state.IsOpen() && !current.State.IsOpen()) {
            var duplicate = Pulls.SingleOrDefault(pull => pull.State.IsOpen()
                && string.Equals(pull.RepositoryKey, current.RepositoryKey, StringComparison.Ordinal)
                && string.Equals(pull.Head, current.Head, StringComparison.Ordinal));
            if (duplicate is not null) {
                return (this, new PullStateResult(null, duplicate));
            }
        }
        var change = new PullStateChange(state, changedBy, now, changedBy == Actor.Agent);
        // Claude 自身が変えたなら、それより前の変化も Claude は知っているので配信済みにする。
        var history = (current.StateChanges ?? [])
            .Select(previous => changedBy == Actor.Agent ? previous with { DeliveredToAgent = true } : previous);
        var (book, updated) = Replace(pullId, pull => pull with {
            State = state,
            UpdatedAt = now,
            StateChanges = [.. history, change],
        })!.Value;
        return (book, new PullStateResult(updated, null));
    }

    /// <summary>Claude に未配信の状態の変化を、変えた順に集める。1つの PR で何度か変わっていれば、未配信のうち最後の変化だけを返す。</summary>
    /// <param name="pullIds">対象の PR の ID。</param>
    /// <returns>配信する状態の変化。</returns>
    public IReadOnlyList<PullStateEvent> CollectUndeliveredStateChanges(IReadOnlySet<string> pullIds) {
        return Pulls
            .Where(pull => pullIds.Contains(pull.Id))
            .Select(pull => (Pull: pull, Last: pull.StateChanges?.LastOrDefault(change => !change.DeliveredToAgent)))
            .Where(item => item.Last is not null)
            .OrderBy(item => item.Last!.ChangedAt)
            .Select(item => new PullStateEvent(item.Pull, item.Last!.State))
            .ToList();
    }

    /// <summary>指定した PR の状態の変化をすべて配信したことにする。</summary>
    /// <param name="pullIds">配信した PR の ID。</param>
    /// <returns>更新後の一覧。</returns>
    public PullBook MarkStateChangesDelivered(IEnumerable<string> pullIds) {
        var delivered = pullIds.ToHashSet(StringComparer.Ordinal);
        return this with {
            Pulls = Pulls.Select(pull => delivered.Contains(pull.Id) && pull.StateChanges is not null
                ? pull with { StateChanges = pull.StateChanges.Select(change => change with { DeliveredToAgent = true }).ToList() }
                : pull).ToList(),
        };
    }

    /// <summary>1つの PR について残す Head の記録の上限。古いものから消す。</summary>
    public const int MaxHeadRecords = 50;

    /// <summary>
    /// Head のコミットを記録する。前回の記録と同じコミットなら記録しない。記録は <see cref="MaxHeadRecords"/> 件まで残す。
    /// </summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="record">記録する Head。</param>
    /// <returns>更新後の一覧と、記録した後の PR。PR がなければ <see langword="null"/>。</returns>
    public (PullBook Book, PullRequest Pull)? RecordHead(string pullId, HeadRecord record) {
        var current = Find(pullId);
        if (current is null) {
            return null;
        }
        if (string.Equals(current.HeadRecords?.LastOrDefault()?.Sha, record.Sha, StringComparison.Ordinal)) {
            return (this, current);
        }
        return Replace(pullId, pull => pull with {
            UpdatedAt = record.RecordedAt,
            HeadRecords = [.. (pull.HeadRecords ?? []).TakeLast(MaxHeadRecords - 1), record],
        });
    }

    /// <summary>1つの PR を置き換える。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="change">置き換え後の PR を作る処理。</param>
    /// <returns>更新後の一覧と、更新後の PR。PR がなければ <see langword="null"/>。</returns>
    public (PullBook Book, PullRequest Pull)? Replace(string pullId, Func<PullRequest, PullRequest> change) {
        var current = Find(pullId);
        if (current is null) {
            return null;
        }
        var updated = change(current);
        var pulls = Pulls.Select(pull => ReferenceEquals(pull, current) ? updated : pull).ToList();
        return (this with { Pulls = pulls }, updated);
    }
}
