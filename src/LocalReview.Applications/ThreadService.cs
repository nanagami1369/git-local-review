using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>UI に出すスレッド。</summary>
/// <param name="Thread">スレッド。</param>
/// <param name="IsOutdated">コメントした行が今の差分に見つからない（内容が変わった）なら <see langword="true"/>。</param>
/// <param name="Location">今の差分で表示する行範囲。行の追加・削除でずれていれば付け直した位置。outdated なら <see langword="null"/>。</param>
public sealed record ThreadView(ReviewThread Thread, bool IsOutdated, ThreadLocation? Location);

/// <summary>UI に出す1ファイルの差分とスレッド。</summary>
/// <param name="File">サイドバイサイドの差分。</param>
/// <param name="Threads">このファイルのスレッド。作成順。</param>
public sealed record ReviewFileView(FileView File, IReadOnlyList<ThreadView> Threads);

/// <summary>PR ごとのスレッドの件数。</summary>
/// <param name="Open">未解決のスレッドの数。</param>
/// <param name="AwaitingHuman">未解決で、最後のメッセージが Claude のスレッドの数（ユーザーが読むべき件数）。</param>
/// <param name="AwaitingAgent">未解決で、最後のメッセージがユーザーのスレッドの数（Claude の返事待ち）。</param>
public sealed record ThreadCounts(int Open, int AwaitingHuman, int AwaitingAgent) {
    /// <summary>スレッドがない状態。</summary>
    public static ThreadCounts None { get; } = new(0, 0, 0);
}

/// <summary>Claude に渡すスレッドの行範囲。行の追加・削除でずれていれば今の位置。outdated ならコメントした時点の位置。</summary>
/// <param name="Side">列。<c>old</c>（変更前）か <c>new</c>（変更後）。</param>
/// <param name="Start">最初の行番号。</param>
/// <param name="End">最後の行番号。</param>
public sealed record AgentRange(string Side, int Start, int End);

/// <summary>Claude に渡すメッセージ。</summary>
/// <param name="Author">送信者。<c>human</c> か <c>agent</c>。</param>
/// <param name="Body">本文。</param>
public sealed record AgentMessage(string Author, string Body);

/// <summary>Claude に渡すスレッド。ファイルのステータスは含めない。</summary>
/// <param name="Id">スレッドの ID。</param>
/// <param name="PullId">スレッドの PR の ID。</param>
/// <param name="File">ファイルのパス。</param>
/// <param name="Range">行範囲。</param>
/// <param name="Code">コメントした時点の対象コード。</param>
/// <param name="Outdated">対象コードが今のファイルに見つからない（内容が変わった）なら <see langword="true"/>。行がずれただけなら <see langword="false"/>。今の範囲にファイルがない場合も <see langword="true"/>。</param>
/// <param name="Resolved">解決済みなら <see langword="true"/>。</param>
/// <param name="Messages">メッセージ。古い順。</param>
public sealed record AgentThread(
    string Id, string PullId, string File, AgentRange Range, string Code, bool Outdated, bool Resolved, IReadOnlyList<AgentMessage> Messages);

/// <summary>Claude に渡す PR の要約。イベントに添える。</summary>
/// <param name="Id">PR の ID。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Repository">リポジトリの作業ツリーのルート（最後に起票した作業ツリー）。</param>
public sealed record AgentPullReference(string Id, string Title, string Repository);

/// <summary>Claude に渡すイベント。</summary>
/// <param name="Type"><c>thread.created</c>、<c>thread.replied</c>、<c>thread.reopened</c>、<c>pull.archived</c>、<c>pull.unarchived</c> のいずれか。</param>
/// <param name="Pull">対象の PR。</param>
/// <param name="Thread">対象のスレッド。PR のイベントでは <see langword="null"/>。</param>
public sealed record AgentEventView(string Type, AgentPullReference Pull, AgentThread? Thread);

/// <summary>lr wait の出力。</summary>
/// <param name="Events">配信するイベント。</param>
public sealed record AgentEventsResponse(IReadOnlyList<AgentEventView> Events);

/// <summary>lr threads の出力。</summary>
/// <param name="Threads">スレッド。</param>
public sealed record AgentThreadsResponse(IReadOnlyList<AgentThread> Threads);

/// <summary>lr reply の結果。</summary>
/// <param name="ThreadId">返信したスレッドの ID。</param>
/// <param name="AgentWaiting">スレッドのリポジトリを待ち受けている lr wait があれば <see langword="true"/>。</param>
public sealed record AgentReplyResponse(string ThreadId, bool AgentWaiting);

/// <summary>スレッドの作成、メッセージ、解決と、Claude へ渡す形への変換を扱う。</summary>
/// <param name="store">スレッドのストア。</param>
/// <param name="stateStore">レビューのステートのストア。</param>
/// <param name="pullService">PR サービス。</param>
/// <param name="diffService">差分取得サービス。</param>
/// <param name="inbox">Claude へのメッセージ配信。</param>
/// <param name="notifier">UI への通知。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class ThreadService(
    IBookStore<ThreadBook> store,
    IReviewStateStore stateStore,
    PullService pullService,
    DiffService diffService,
    AgentInbox inbox,
    IReviewNotifier notifier,
    TimeProvider timeProvider) {
    /// <summary>メッセージの本文の上限の文字数。</summary>
    public const int MaxBodyLength = 20_000;

    /// <summary>スレッドのストア。</summary>
    private readonly IBookStore<ThreadBook> _store = store;

    /// <summary>レビューのステートのストア。最後に開いたファイルの記録に使う。</summary>
    private readonly IReviewStateStore _stateStore = stateStore;

    /// <summary>PR サービス。</summary>
    private readonly PullService _pullService = pullService;

    /// <summary>差分取得サービス。</summary>
    private readonly DiffService _diffService = diffService;

    /// <summary>Claude へのメッセージ配信。</summary>
    private readonly AgentInbox _inbox = inbox;

    /// <summary>UI への通知。</summary>
    private readonly IReviewNotifier _notifier = notifier;

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>PR の1ファイルの差分を、そのファイルのスレッドと一緒に取得する。開いたファイルとして記録する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>差分とスレッド。</returns>
    public async Task<ReviewFileView> GetFileAsync(string pullId, string path, CancellationToken cancellationToken) {
        var pull = await _pullService.GetAsync(pullId, cancellationToken);
        var fileTask = _diffService.GetFileAsync(pull, path, cancellationToken);
        var bookTask = _store.LoadAsync(cancellationToken);
        var file = await fileTask;
        var book = await bookTask;
        var threads = book.Threads
            .Where(thread => string.Equals(thread.PullId, pullId, StringComparison.Ordinal) && string.Equals(thread.Path, path, StringComparison.Ordinal))
            .Select(thread => {
                var location = ThreadAnchors.Locate(thread, ThreadAnchors.MapLines(file.Rows, thread.Side));
                return new ThreadView(thread, location is null, location);
            })
            .ToList();
        await _stateStore.SaveLastFileAsync(pullId, path, cancellationToken);
        return new ReviewFileView(file, threads);
    }

    /// <summary>PR の未解決のスレッドの数を、ファイルのパスごとに数える。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>パスをキーにした未解決のスレッドの数。</returns>
    public async Task<IReadOnlyDictionary<string, int>> CountOpenThreadsAsync(string pullId, CancellationToken cancellationToken) {
        var book = await _store.LoadAsync(cancellationToken);
        return book.Threads
            .Where(thread => !thread.Resolved && string.Equals(thread.PullId, pullId, StringComparison.Ordinal))
            .GroupBy(thread => thread.Path, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
    }

    /// <summary>PR ごとにスレッドの件数を数える。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR の ID をキーにした件数。スレッドのない PR は含まない。</returns>
    public async Task<IReadOnlyDictionary<string, ThreadCounts>> CountByPullAsync(CancellationToken cancellationToken) {
        var book = await _store.LoadAsync(cancellationToken);
        return book.Threads
            .Where(thread => !thread.Resolved)
            .GroupBy(thread => thread.PullId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => new ThreadCounts(
                    group.Count(),
                    group.Count(thread => thread.Messages[^1].Author == MessageAuthor.Agent),
                    group.Count(thread => thread.IsAwaitingAgent())),
                StringComparer.Ordinal);
    }

    /// <summary>PR の今の範囲で表示している行範囲にスレッドを作る。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="side">コメントする列。</param>
    /// <param name="startLine">範囲の最初の行番号。</param>
    /// <param name="endLine">範囲の最後の行番号。</param>
    /// <param name="body">最初のメッセージの本文。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>作成したスレッド。</returns>
    /// <exception cref="PullArchivedException">PR がアーカイブ済みのとき。</exception>
    /// <exception cref="ReviewException">本文が空、またはその行範囲が今の差分にないとき。</exception>
    public async Task<ReviewThread> CreateAsync(
        string pullId, string path, ThreadSide side, int startLine, int endLine, string body, CancellationToken cancellationToken) {
        var text = NormalizeBody(body);
        var pull = await _pullService.GetActiveAsync(pullId, cancellationToken);
        var file = await _diffService.GetFileAsync(pull, path, cancellationToken);
        var snapshot = ThreadAnchors.TakeSnapshot(ThreadAnchors.MapLines(file.Rows, side), startLine, endLine)
            ?? throw new ReviewException($"「{path}」の {startLine}〜{endLine} 行目は今の差分にありません。画面を読み込み直してください。");
        var now = _timeProvider.GetUtcNow();
        var thread = await _store.UpdateAsync(book => book.Create(pullId, path, side, startLine, endLine, snapshot, text, now), cancellationToken);
        AfterHumanActivity(thread);
        return thread;
    }

    /// <summary>ユーザーの返信を追加する。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="body">本文。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>更新後のスレッド。</returns>
    public async Task<ReviewThread> AddHumanMessageAsync(string threadId, string body, CancellationToken cancellationToken) {
        var thread = await AddMessageAsync(threadId, MessageAuthor.Human, body, cancellationToken);
        AfterHumanActivity(thread);
        return thread;
    }

    /// <summary>Claude の返信を追加する。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="body">本文。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>返信の結果。スレッドのリポジトリを待ち受けている lr wait があるかを含む。</returns>
    public async Task<AgentReplyResponse> AddAgentReplyAsync(string threadId, string body, CancellationToken cancellationToken) {
        var thread = await AddMessageAsync(threadId, MessageAuthor.Agent, body, cancellationToken);
        _notifier.ThreadsChanged(thread.PullId, thread.Path);
        var pull = await _pullService.GetAsync(thread.PullId, cancellationToken);
        return new AgentReplyResponse(thread.Id, _inbox.IsWaiting(pull.RepositoryKey));
    }

    /// <summary>スレッドを解決済みにする、または再び開く。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="resolved">解決済みにするなら <see langword="true"/>。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>更新後のスレッド。</returns>
    /// <exception cref="ThreadNotFoundException">スレッドが存在しないとき。</exception>
    /// <exception cref="PullArchivedException">PR がアーカイブ済みのとき。</exception>
    public async Task<ReviewThread> SetResolvedAsync(string threadId, bool resolved, CancellationToken cancellationToken) {
        await EnsureActiveAsync(threadId, cancellationToken);
        var thread = await _store.UpdateAsync(book => book.SetResolved(threadId, resolved) ?? throw new ThreadNotFoundException(threadId), cancellationToken);
        if (resolved) {
            _notifier.ThreadsChanged(thread.PullId, thread.Path);
        } else {
            AfterHumanActivity(thread);
        }
        return thread;
    }

    /// <summary>Claude 向けの形式でスレッドを取得する。</summary>
    /// <param name="pullIds">対象の PR の ID。</param>
    /// <param name="awaitingOnly">Claude の返事を待っているスレッドだけにするなら <see langword="true"/>。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>スレッド。</returns>
    public async Task<AgentThreadsResponse> ListForAgentAsync(IReadOnlySet<string> pullIds, bool awaitingOnly, CancellationToken cancellationToken) {
        var book = await _store.LoadAsync(cancellationToken);
        var threads = book.Threads
            .Where(thread => pullIds.Contains(thread.PullId) && (!awaitingOnly || thread.IsAwaitingAgent()))
            .ToList();
        return new AgentThreadsResponse(await ToAgentThreadsAsync(threads, cancellationToken));
    }

    /// <summary>リポジトリの集合で、ユーザーの未配信の書き込みを待ち受け、Claude 向けの形式に変換する。</summary>
    /// <param name="repositoryKeys">待ち受けるリポジトリのキー。</param>
    /// <param name="cancellationToken">キャンセルトークン。lr wait の切断時にキャンセルされる。</param>
    /// <returns>配信するイベント。PR の状態の変化を先に並べる。別の lr wait が同じリポジトリを待ち受けていれば <see langword="null"/>。</returns>
    public async Task<AgentEventsResponse?> WaitForAgentAsync(IReadOnlySet<string> repositoryKeys, CancellationToken cancellationToken) {
        var result = await _inbox.WaitAsync(repositoryKeys, cancellationToken);
        if (result.IsBusy) {
            return null;
        }
        var pullViews = result.PullEvents.Select(item => new AgentEventView(
            item.State == PullState.Archived ? "pull.archived" : "pull.unarchived",
            ToReference(item.Pull),
            null));
        var threads = await ToAgentThreadsAsync(result.ThreadEvents.Select(item => item.Thread).ToList(), cancellationToken);
        var pulls = (await _pullService.ListAsync(cancellationToken)).ToDictionary(pull => pull.Id, StringComparer.Ordinal);
        var threadViews = result.ThreadEvents.Zip(threads, (item, thread) => {
            var reference = pulls.TryGetValue(thread.PullId, out var pull) ? ToReference(pull) : new AgentPullReference(thread.PullId, "", "");
            return new AgentEventView(EventType(item.Kind), reference, thread);
        });
        return new AgentEventsResponse([.. pullViews, .. threadViews]);
    }

    /// <summary>PR を Claude に渡す要約にする。</summary>
    /// <param name="pull">PR。</param>
    /// <returns>PR の要約。</returns>
    private static AgentPullReference ToReference(PullRequest pull) {
        return new AgentPullReference(pull.Id, pull.Title, pull.WorkTreeRoot);
    }

    /// <summary>Claude の返事を待っているスレッドの数を数える。</summary>
    /// <param name="pullIds">対象の PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>返事を待っているスレッドの数。</returns>
    public async Task<int> CountAwaitingAgentAsync(IReadOnlySet<string> pullIds, CancellationToken cancellationToken) {
        var book = await _store.LoadAsync(cancellationToken);
        return book.Threads.Count(thread => pullIds.Contains(thread.PullId) && thread.IsAwaitingAgent());
    }

    /// <summary>メッセージを追加する。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="author">送信者。</param>
    /// <param name="body">本文。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>更新後のスレッド。</returns>
    /// <exception cref="ThreadNotFoundException">スレッドが存在しないとき。</exception>
    /// <exception cref="PullArchivedException">PR がアーカイブ済みのとき。</exception>
    private async Task<ReviewThread> AddMessageAsync(string threadId, MessageAuthor author, string body, CancellationToken cancellationToken) {
        var text = NormalizeBody(body);
        await EnsureActiveAsync(threadId, cancellationToken);
        var now = _timeProvider.GetUtcNow();
        return await _store.UpdateAsync(
            book => book.AddMessage(threadId, author, text, now) ?? throw new ThreadNotFoundException(threadId),
            cancellationToken);
    }

    /// <summary>スレッドの PR がアクティブか検証する。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>検証の完了を表すタスク。</returns>
    /// <exception cref="ThreadNotFoundException">スレッドが存在しないとき。</exception>
    /// <exception cref="PullArchivedException">PR がアーカイブ済みのとき。</exception>
    private async Task EnsureActiveAsync(string threadId, CancellationToken cancellationToken) {
        var book = await _store.LoadAsync(cancellationToken);
        var thread = book.Find(threadId) ?? throw new ThreadNotFoundException(threadId);
        await _pullService.GetActiveAsync(thread.PullId, cancellationToken);
    }

    /// <summary>ユーザーの書き込み後に、UI と lr wait に通知する。</summary>
    /// <param name="thread">更新したスレッド。</param>
    private void AfterHumanActivity(ReviewThread thread) {
        _notifier.ThreadsChanged(thread.PullId, thread.Path);
        _inbox.NotifyArrival();
    }

    /// <summary>
    /// スレッドを Claude 向けの形式にする。outdated は PR のデフォルトの範囲（分岐点 → 最新）の差分と比べて決める。
    /// UI で選んでいる範囲に左右されないようにするため。
    /// </summary>
    /// <param name="threads">変換するスレッド。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>Claude に渡すスレッド。<paramref name="threads"/> と同じ順。</returns>
    private async Task<IReadOnlyList<AgentThread>> ToAgentThreadsAsync(IReadOnlyList<ReviewThread> threads, CancellationToken cancellationToken) {
        if (threads.Count == 0) {
            return [];
        }
        var rowsByFile = new Dictionary<(string PullId, string Path), IReadOnlyList<SideBySideRow>?>();
        foreach (var group in threads.GroupBy(thread => thread.PullId, StringComparer.Ordinal)) {
            var changes = await TryGetDefaultChangesAsync(group.Key, cancellationToken);
            foreach (var path in group.Select(thread => thread.Path).Distinct(StringComparer.Ordinal)) {
                var inRange = changes is not null && DiffService.FindFile(changes, path) is not null;
                rowsByFile[(group.Key, path)] = inRange ? (await _diffService.GetFileAsync(changes!, path, cancellationToken)).Rows : null;
            }
        }
        return threads.Select(thread => {
            var rows = rowsByFile[(thread.PullId, thread.Path)];
            var location = rows is null ? null : ThreadAnchors.Locate(thread, ThreadAnchors.MapLines(rows, thread.Side));
            return new AgentThread(
                thread.Id,
                thread.PullId,
                thread.Path,
                new AgentRange(
                    thread.Side == ThreadSide.Old ? "old" : "new",
                    location?.StartLine ?? thread.StartLine,
                    location?.EndLine ?? thread.EndLine),
                string.Join('\n', thread.CodeSnapshot),
                location is null,
                thread.Resolved,
                thread.Messages.Select(message => new AgentMessage(message.Author == MessageAuthor.Human ? "human" : "agent", message.Body)).ToList());
        }).ToList();
    }

    /// <summary>PR のデフォルトの範囲の変更の一覧を取得する。リポジトリやブランチが見つからなければ取得しない。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>変更の一覧。取得できなければ <see langword="null"/>。このときスレッドは outdated として渡す。</returns>
    private async Task<ChangeSet?> TryGetDefaultChangesAsync(string pullId, CancellationToken cancellationToken) {
        try {
            var pull = await _pullService.GetAsync(pullId, cancellationToken);
            return await _diffService.GetDefaultChangesAsync(pull, cancellationToken);
        } catch (ReviewException) {
            return null;
        }
    }

    /// <summary>イベントの種類を出力の名前にする。</summary>
    /// <param name="kind">イベントの種類。</param>
    /// <returns>出力に使う名前。</returns>
    private static string EventType(AgentEventKind kind) {
        return kind switch {
            AgentEventKind.Created => "thread.created",
            AgentEventKind.Reopened => "thread.reopened",
            _ => "thread.replied",
        };
    }

    /// <summary>本文の前後の空白を除き、空や長すぎる本文を拒否する。改行は LF にそろえる。</summary>
    /// <param name="body">本文。</param>
    /// <returns>正規化した本文。</returns>
    /// <exception cref="ReviewException">本文が空、または長すぎるとき。</exception>
    private static string NormalizeBody(string body) {
        var text = body.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.Length == 0) {
            throw new ReviewException("本文を入力してください。");
        }
        if (text.Length > MaxBodyLength) {
            throw new ReviewException($"本文は {MaxBodyLength} 文字までです。");
        }
        return text;
    }
}
