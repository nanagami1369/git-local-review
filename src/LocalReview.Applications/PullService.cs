using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>起票のリクエスト。</summary>
/// <param name="Directory">起票するリポジトリの中のフォルダー（lr コマンドのカレントフォルダー）。</param>
/// <param name="Base">Base のブランチ名。</param>
/// <param name="Head">Head のブランチ名。<see langword="null"/> なら <paramref name="Directory"/> でチェックアウトしているブランチ。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Body">Description（Markdown）。</param>
public sealed record CreatePullRequest(string Directory, string Base, string? Head, string Title, string? Body);

/// <summary>PR の書き換えのリクエスト。<see langword="null"/> の項目は変えない。</summary>
/// <param name="Title">タイトル。</param>
/// <param name="Body">Description（Markdown）。</param>
/// <param name="Base">Base のブランチ名。</param>
public sealed record EditPullRequest(string? Title, string? Body, string? Base);

/// <summary>PR の起票、書き換え、取得を扱う。</summary>
/// <param name="store">PR のストア。</param>
/// <param name="locator">リポジトリの探索。</param>
/// <param name="gitFactory">git の操作を作るファクトリー。</param>
/// <param name="inbox">Claude へのイベント配信。</param>
/// <param name="notifier">UI への通知。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class PullService(
    IBookStore<PullBook> store,
    IRepositoryLocator locator,
    IGitRepositoryFactory gitFactory,
    AgentInbox inbox,
    IReviewNotifier notifier,
    TimeProvider timeProvider) {
    /// <summary>タイトルの上限の文字数。</summary>
    public const int MaxTitleLength = 200;

    /// <summary>Description の上限の文字数。</summary>
    public const int MaxBodyLength = 100_000;

    /// <summary>PR のストア。</summary>
    private readonly IBookStore<PullBook> _store = store;

    /// <summary>リポジトリの探索。</summary>
    private readonly IRepositoryLocator _locator = locator;

    /// <summary>git の操作を作るファクトリー。</summary>
    private readonly IGitRepositoryFactory _gitFactory = gitFactory;

    /// <summary>Claude へのイベント配信。</summary>
    private readonly AgentInbox _inbox = inbox;

    /// <summary>UI への通知。</summary>
    private readonly IReviewNotifier _notifier = notifier;

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>フォルダーを含むリポジトリを探す。</summary>
    /// <param name="directory">リポジトリの中のフォルダー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>リポジトリの場所。</returns>
    /// <exception cref="ReviewException">git リポジトリの外のとき。</exception>
    public async Task<RepositoryLocation> LocateAsync(string directory, CancellationToken cancellationToken) {
        return await _locator.LocateAsync(directory, cancellationToken)
            ?? throw new ReviewException($"「{directory}」は git リポジトリの中ではありません。");
    }

    /// <summary>PR を起票する。同じ Head のアクティブな PR があれば起票しない。</summary>
    /// <param name="request">起票のリクエスト。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>起票の結果。</returns>
    /// <exception cref="ReviewException">ブランチが見つからない、タイトルが不正などのとき。</exception>
    public async Task<PullCreation> CreateAsync(CreatePullRequest request, CancellationToken cancellationToken) {
        var location = await LocateAsync(request.Directory, cancellationToken);
        var title = NormalizeTitle(request.Title);
        var body = NormalizeBody(request.Body ?? "");
        var head = string.IsNullOrWhiteSpace(request.Head) ? location.CurrentBranch : request.Head.Trim();
        if (head is null) {
            throw new ReviewException("今の作業ツリーはブランチをチェックアウトしていません（detached HEAD）。--head で Head のブランチを指定してください。");
        }
        var baseBranch = request.Base.Trim();
        if (string.Equals(baseBranch, head, StringComparison.Ordinal)) {
            throw new ReviewException("Base と Head に同じブランチは指定できません。");
        }
        var git = _gitFactory.Open(location.CommonDirectory);
        var headSha = await ResolveLocalBranchAsync(git, head, cancellationToken)
            ?? throw new ReviewException($"Head のブランチ「{head}」が見つかりません。Head にはローカルのブランチを指定してください。");
        var baseSha = await EnsureBaseExistsAsync(git, baseBranch, cancellationToken);
        var mergeBase = await git.FindMergeBaseAsync(headSha, baseSha, cancellationToken);

        var draft = new PullDraft(location.Key, location.CommonDirectory, location.WorkTreeRoot, title, body, baseBranch, head);
        var now = _timeProvider.GetUtcNow();
        var result = await _store.UpdateAsync(book => {
            var (created, creation) = book.Create(draft, now);
            // 起票した時点の Head を最初の記録にする。共通の履歴がなければ差分も出せないので記録しない。
            if (creation.Pull is null || mergeBase is null) {
                return (created, creation);
            }
            var (recorded, pull) = created.RecordHead(creation.Pull.Id, new HeadRecord(headSha, mergeBase, now))!.Value;
            return (recorded, creation with { Pull = pull });
        }, cancellationToken);
        if (result.Pull is not null) {
            _notifier.PullChanged(result.Pull.Id);
        }
        return result;
    }

    /// <summary>PR のタイトル、Description、Base を書き換える。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="request">書き換えのリクエスト。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>書き換えた後の PR。</returns>
    /// <exception cref="PullNotFoundException">PR が存在しないとき。</exception>
    /// <exception cref="PullArchivedException">PR がアーカイブ済みのとき。</exception>
    /// <exception cref="ReviewException">Base のブランチが見つからない、タイトルが不正などのとき。</exception>
    public async Task<PullRequest> EditAsync(string pullId, EditPullRequest request, CancellationToken cancellationToken) {
        var current = await GetActiveAsync(pullId, cancellationToken);
        var title = request.Title is null ? null : NormalizeTitle(request.Title);
        var body = request.Body is null ? null : NormalizeBody(request.Body);
        var baseBranch = request.Base?.Trim();
        if (baseBranch is not null) {
            if (string.Equals(baseBranch, current.Head, StringComparison.Ordinal)) {
                throw new ReviewException("Base と Head に同じブランチは指定できません。");
            }
            await EnsureBaseExistsAsync(_gitFactory.Open(current.CommonDirectory), baseBranch, cancellationToken);
        }
        var now = _timeProvider.GetUtcNow();
        var updated = await _store.UpdateAsync(book => {
            var replaced = book.Replace(pullId, pull => {
                if (pull.State == PullState.Archived) {
                    throw new PullArchivedException(pullId);
                }
                return pull with {
                    Title = title ?? pull.Title,
                    Body = body ?? pull.Body,
                    Base = baseBranch ?? pull.Base,
                    UpdatedAt = now,
                };
            }) ?? throw new PullNotFoundException(pullId);
            return replaced;
        }, cancellationToken);
        _notifier.PullChanged(pullId);
        return updated;
    }

    /// <summary>ユーザーが PR をアーカイブする。アーカイブは Claude に配信する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>アーカイブした後の PR。</returns>
    /// <exception cref="PullNotFoundException">PR が存在しないとき。</exception>
    public Task<PullRequest> ArchiveAsync(string pullId, CancellationToken cancellationToken) {
        return ChangeStateAsync(pullId, PullState.Archived, MessageAuthor.Human, cancellationToken);
    }

    /// <summary>PR をアーカイブから戻す。ユーザーが戻したときは Claude に配信する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="changedBy">戻す人。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>戻した後の PR。</returns>
    /// <exception cref="PullNotFoundException">PR が存在しないとき。</exception>
    /// <exception cref="DuplicatePullException">同じ Head のアクティブな PR がすでにあるとき。</exception>
    public Task<PullRequest> UnarchiveAsync(string pullId, MessageAuthor changedBy, CancellationToken cancellationToken) {
        return ChangeStateAsync(pullId, PullState.Active, changedBy, cancellationToken);
    }

    /// <summary>PR の状態を変える。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="state">変えた後の状態。</param>
    /// <param name="changedBy">変える人。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>変えた後の PR。</returns>
    /// <exception cref="PullNotFoundException">PR が存在しないとき。</exception>
    /// <exception cref="DuplicatePullException">同じ Head のアクティブな PR がすでにあるとき。</exception>
    private async Task<PullRequest> ChangeStateAsync(string pullId, PullState state, MessageAuthor changedBy, CancellationToken cancellationToken) {
        var now = _timeProvider.GetUtcNow();
        var result = await _store.UpdateAsync(
            book => book.ChangeState(pullId, state, changedBy, now) ?? throw new PullNotFoundException(pullId),
            cancellationToken);
        if (result.Duplicate is { } duplicate) {
            throw new DuplicatePullException(duplicate);
        }
        _notifier.PullChanged(pullId);
        if (changedBy == MessageAuthor.Human) {
            _inbox.NotifyArrival();
        }
        return result.Pull!;
    }

    /// <summary>PR を取得する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR。</returns>
    /// <exception cref="PullNotFoundException">PR が存在しないとき。</exception>
    public async Task<PullRequest> GetAsync(string pullId, CancellationToken cancellationToken) {
        var book = await _store.LoadAsync(cancellationToken);
        return book.Find(pullId) ?? throw new PullNotFoundException(pullId);
    }

    /// <summary>アクティブな PR を取得する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR。</returns>
    /// <exception cref="PullNotFoundException">PR が存在しないとき。</exception>
    /// <exception cref="PullArchivedException">PR がアーカイブ済みのとき。</exception>
    public async Task<PullRequest> GetActiveAsync(string pullId, CancellationToken cancellationToken) {
        var pull = await GetAsync(pullId, cancellationToken);
        return pull.State == PullState.Active ? pull : throw new PullArchivedException(pullId);
    }

    /// <summary>すべての PR を取得する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR。起票順。</returns>
    public async Task<IReadOnlyList<PullRequest>> ListAsync(CancellationToken cancellationToken) {
        var book = await _store.LoadAsync(cancellationToken);
        return book.Pulls;
    }

    /// <summary>範囲セレクターの選択を保存する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="selection">保存する選択。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存の完了を表すタスク。</returns>
    /// <exception cref="PullNotFoundException">PR が存在しないとき。</exception>
    public async Task SaveSelectionAsync(string pullId, ReviewSelection selection, CancellationToken cancellationToken) {
        await _store.UpdateAsync(
            book => book.Replace(pullId, pull => pull with { Selection = selection }) ?? throw new PullNotFoundException(pullId),
            cancellationToken);
    }

    /// <summary>Head のコミットを記録する。前回の記録と同じコミットなら記録しない。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="record">記録する Head。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>記録した後の PR。</returns>
    /// <exception cref="PullNotFoundException">PR が存在しないとき。</exception>
    public async Task<PullRequest> RecordHeadAsync(string pullId, HeadRecord record, CancellationToken cancellationToken) {
        return await _store.UpdateAsync(
            book => book.RecordHead(pullId, record) ?? throw new PullNotFoundException(pullId),
            cancellationToken);
    }

    /// <summary>ローカルのブランチをコミットの SHA に解決する。</summary>
    /// <param name="git">git の操作。</param>
    /// <param name="branch">ブランチ名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの SHA。ブランチがなければ <see langword="null"/>。</returns>
    public static Task<string?> ResolveLocalBranchAsync(IGitRepository git, string branch, CancellationToken cancellationToken) {
        return git.ResolveCommitAsync($"refs/heads/{branch}", cancellationToken);
    }

    /// <summary>Base のブランチをコミットの SHA に解決する。ローカルのブランチ、リモート追跡ブランチの順に探す。</summary>
    /// <param name="git">git の操作。</param>
    /// <param name="branch">ブランチ名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの SHA。ブランチがなければ <see langword="null"/>。</returns>
    public static async Task<string?> ResolveBaseBranchAsync(IGitRepository git, string branch, CancellationToken cancellationToken) {
        return await git.ResolveCommitAsync($"refs/heads/{branch}", cancellationToken)
            ?? await git.ResolveCommitAsync($"refs/remotes/{branch}", cancellationToken);
    }

    /// <summary>Base のブランチがあるか検証する。</summary>
    /// <param name="git">git の操作。</param>
    /// <param name="branch">ブランチ名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>Base の先頭のコミット SHA。</returns>
    /// <exception cref="ReviewException">ブランチがないとき。</exception>
    private static async Task<string> EnsureBaseExistsAsync(IGitRepository git, string branch, CancellationToken cancellationToken) {
        var sha = branch.Length == 0 ? null : await ResolveBaseBranchAsync(git, branch, cancellationToken);
        return sha ?? throw new ReviewException($"Base のブランチ「{branch}」が見つかりません。ローカルのブランチか、リモート追跡ブランチ（origin/main など）を指定してください。");
    }

    /// <summary>タイトルの前後の空白を除き、空や複数行、長すぎるタイトルを拒否する。</summary>
    /// <param name="title">タイトル。</param>
    /// <returns>正規化したタイトル。</returns>
    /// <exception cref="ReviewException">タイトルが空、複数行、または長すぎるとき。</exception>
    private static string NormalizeTitle(string title) {
        var text = title.Trim();
        if (text.Length == 0) {
            throw new ReviewException("タイトルを指定してください。");
        }
        if (text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal)) {
            throw new ReviewException("タイトルは1行で指定してください。");
        }
        if (text.Length > MaxTitleLength) {
            throw new ReviewException($"タイトルは {MaxTitleLength} 文字までです。");
        }
        return text;
    }

    /// <summary>Description の改行を LF にそろえ、前後の空白を除く。長すぎる Description を拒否する。</summary>
    /// <param name="body">Description。</param>
    /// <returns>正規化した Description。</returns>
    /// <exception cref="ReviewException">長すぎるとき。</exception>
    private static string NormalizeBody(string body) {
        var text = body.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.Length > MaxBodyLength) {
            throw new ReviewException($"Description は {MaxBodyLength} 文字までです。");
        }
        return text;
    }
}
