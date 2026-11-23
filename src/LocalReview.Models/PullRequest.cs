namespace LocalReview.Models;

/// <summary>PR の状態。</summary>
public enum PullState {
    /// <summary>レビュー中。</summary>
    Active,

    /// <summary>アーカイブ済み。読み取り専用。</summary>
    Archived,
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
    ReviewSelection? Selection);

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
/// <param name="Duplicate">同じ Head のアクティブな PR。あれば起票しない。</param>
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
    /// PR を起票する。同じリポジトリで同じ Head のアクティブな PR があれば起票せず、その PR を返す。
    /// </summary>
    /// <param name="draft">起票の内容。</param>
    /// <param name="now">現在日時。</param>
    /// <returns>更新後の一覧と、起票の結果。</returns>
    public (PullBook Book, PullCreation Result) Create(PullDraft draft, DateTimeOffset now) {
        var sameHead = Pulls
            .Where(pull => string.Equals(pull.RepositoryKey, draft.RepositoryKey, StringComparison.Ordinal)
                && string.Equals(pull.Head, draft.Head, StringComparison.Ordinal))
            .ToList();
        var duplicate = sameHead.SingleOrDefault(pull => pull.State == PullState.Active);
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
