namespace LocalReview.Models;

/// <summary>スレッドを付けた列。</summary>
public enum ThreadSide {
    /// <summary>左の列（変更前）。</summary>
    Old,

    /// <summary>右の列（変更後）。</summary>
    New,
}

/// <summary>送信者。</summary>
public enum MessageAuthor {
    /// <summary>レビュアー（人間）。</summary>
    Human,

    /// <summary>Claude Code。</summary>
    Agent,
}

/// <summary>スレッドの1つのメッセージ。</summary>
/// <param name="Id">メッセージの ID。</param>
/// <param name="Author">送信者。</param>
/// <param name="Body">本文（Markdown）。</param>
/// <param name="CreatedAt">送信日時。</param>
/// <param name="DeliveredToAgent">Claude に配信したなら <see langword="true"/>。Claude 自身のメッセージは最初から <see langword="true"/>。</param>
public sealed record ThreadMessage(string Id, MessageAuthor Author, string Body, DateTimeOffset CreatedAt, bool DeliveredToAgent);

/// <summary>差分の行範囲に付けたスレッド。</summary>
/// <param name="Id">スレッドの ID（例: <c>t-12</c>）。</param>
/// <param name="PullId">スレッドを付けた PR の ID。</param>
/// <param name="Path">ファイルのパス（変更後の側）。</param>
/// <param name="Side">コメントした列。</param>
/// <param name="StartLine">範囲の最初の行番号。</param>
/// <param name="EndLine">範囲の最後の行番号。</param>
/// <param name="CodeSnapshot">コメントした時点の対象行。ファイルが変わっても会話の文脈が残り、outdated の判定にも使う。</param>
/// <param name="Resolved">解決済みなら <see langword="true"/>。</param>
/// <param name="ReopenPending">再び開いたことをまだ Claude に配信していなければ <see langword="true"/>。</param>
/// <param name="CreatedAt">作成日時。</param>
/// <param name="Messages">メッセージ。古い順。</param>
public sealed record ReviewThread(
    string Id,
    string PullId,
    string Path,
    ThreadSide Side,
    int StartLine,
    int EndLine,
    IReadOnlyList<string> CodeSnapshot,
    bool Resolved,
    bool ReopenPending,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ThreadMessage> Messages) {
    /// <summary>Claude の返事を待っているか。未解決で、最後のメッセージがユーザーのとき。</summary>
    /// <returns>返事を待っていれば <see langword="true"/>。</returns>
    public bool IsAwaitingAgent() {
        return !Resolved && Messages.Count > 0 && Messages[^1].Author == MessageAuthor.Human;
    }

    /// <summary>Claude に未配信のイベントがあるか。</summary>
    /// <returns>ユーザーの未配信メッセージか、未配信の再開があれば <see langword="true"/>。</returns>
    public bool HasUndelivered() {
        return ReopenPending || Messages.Any(message => !message.DeliveredToAgent);
    }
}

/// <summary>Claude に配信するイベントの種類。</summary>
public enum AgentEventKind {
    /// <summary>新しいスレッド。</summary>
    Created,

    /// <summary>既存のスレッドへのユーザーの返信。</summary>
    Replied,

    /// <summary>解決済みのスレッドを再び開いた。</summary>
    Reopened,
}

/// <summary>Claude に配信するイベント。</summary>
/// <param name="Kind">イベントの種類。</param>
/// <param name="Thread">対象のスレッド。メッセージはすべて含む。</param>
public sealed record AgentEvent(AgentEventKind Kind, ReviewThread Thread);

/// <summary>すべての PR のスレッドと、最後に振った番号。スレッドの操作はここに集める。</summary>
/// <param name="LastThreadNumber">最後に振ったスレッドの番号。</param>
/// <param name="LastMessageNumber">最後に振ったメッセージの番号。</param>
/// <param name="Threads">スレッド。作成順。</param>
public sealed record ThreadBook(int LastThreadNumber, int LastMessageNumber, IReadOnlyList<ReviewThread> Threads) {
    /// <summary>スレッドがない状態。</summary>
    public static ThreadBook Empty { get; } = new(0, 0, []);

    /// <summary>ID が一致するスレッドを探す。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <returns>見つかったスレッド。なければ <see langword="null"/>。</returns>
    public ReviewThread? Find(string threadId) {
        return Threads.SingleOrDefault(thread => string.Equals(thread.Id, threadId, StringComparison.Ordinal));
    }

    /// <summary>ユーザーの最初のメッセージでスレッドを作る。</summary>
    /// <param name="pullId">スレッドを付ける PR の ID。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="side">コメントした列。</param>
    /// <param name="startLine">範囲の最初の行番号。</param>
    /// <param name="endLine">範囲の最後の行番号。</param>
    /// <param name="codeSnapshot">対象行の内容。</param>
    /// <param name="body">最初のメッセージの本文。</param>
    /// <param name="now">現在日時。</param>
    /// <returns>更新後の一覧と、作成したスレッド。</returns>
    public (ThreadBook Book, ReviewThread Thread) Create(
        string pullId, string path, ThreadSide side, int startLine, int endLine, IReadOnlyList<string> codeSnapshot, string body, DateTimeOffset now) {
        var threadNumber = LastThreadNumber + 1;
        var messageNumber = LastMessageNumber + 1;
        var message = new ThreadMessage($"m-{messageNumber}", MessageAuthor.Human, body, now, false);
        var thread = new ReviewThread($"t-{threadNumber}", pullId, path, side, startLine, endLine, codeSnapshot, false, false, now, [message]);
        return (new ThreadBook(threadNumber, messageNumber, [.. Threads, thread]), thread);
    }

    /// <summary>スレッドにメッセージを追加する。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="author">送信者。</param>
    /// <param name="body">本文。</param>
    /// <param name="now">現在日時。</param>
    /// <returns>更新後の一覧と、更新後のスレッド。スレッドがなければ <see langword="null"/>。</returns>
    public (ThreadBook Book, ReviewThread Thread)? AddMessage(string threadId, MessageAuthor author, string body, DateTimeOffset now) {
        var messageNumber = LastMessageNumber + 1;
        var message = new ThreadMessage($"m-{messageNumber}", author, body, now, author == MessageAuthor.Agent);
        var result = Replace(threadId, thread => thread with { Messages = [.. thread.Messages, message] });
        return result is { } updated ? (updated.Book with { LastMessageNumber = messageNumber }, updated.Thread) : null;
    }

    /// <summary>スレッドを解決済みにする、または再び開く。再び開いたことは Claude に配信する。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="resolved">解決済みにするなら <see langword="true"/>。</param>
    /// <returns>更新後の一覧と、更新後のスレッド。スレッドがなければ <see langword="null"/>。</returns>
    public (ThreadBook Book, ReviewThread Thread)? SetResolved(string threadId, bool resolved) {
        return Replace(threadId, thread => thread.Resolved == resolved
            ? thread
            : thread with { Resolved = resolved, ReopenPending = !resolved });
    }

    /// <summary>Claude に未配信のイベントを、スレッドの作成順に集める。</summary>
    /// <returns>配信するイベント。</returns>
    public IReadOnlyList<AgentEvent> CollectUndelivered() {
        return Threads.Where(thread => thread.HasUndelivered()).Select(thread => {
            var kind = !thread.Messages[0].DeliveredToAgent ? AgentEventKind.Created
                : thread.ReopenPending ? AgentEventKind.Reopened
                : AgentEventKind.Replied;
            return new AgentEvent(kind, thread);
        }).ToList();
    }

    /// <summary>指定したスレッドのイベントをすべて配信したことにする。</summary>
    /// <param name="threadIds">配信したスレッドの ID。</param>
    /// <returns>更新後の一覧。</returns>
    public ThreadBook MarkDelivered(IEnumerable<string> threadIds) {
        var delivered = threadIds.ToHashSet(StringComparer.Ordinal);
        return this with {
            Threads = Threads.Select(thread => delivered.Contains(thread.Id)
                ? thread with {
                    ReopenPending = false,
                    Messages = thread.Messages.Select(message => message with { DeliveredToAgent = true }).ToList(),
                }
                : thread).ToList(),
        };
    }

    /// <summary>1つのスレッドを置き換える。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="change">置き換え後のスレッドを作る処理。</param>
    /// <returns>更新後の一覧と、更新後のスレッド。スレッドがなければ <see langword="null"/>。</returns>
    private (ThreadBook Book, ReviewThread Thread)? Replace(string threadId, Func<ReviewThread, ReviewThread> change) {
        var current = Find(threadId);
        if (current is null) {
            return null;
        }
        var updated = change(current);
        var threads = Threads.Select(thread => ReferenceEquals(thread, current) ? updated : thread).ToList();
        return (this with { Threads = threads }, updated);
    }
}

/// <summary>スレッドと差分の行の対応を扱う。</summary>
public static class ThreadAnchors {
    /// <summary>差分の行から、指定した列の行番号と内容の対応を作る。</summary>
    /// <param name="rows">サイドバイサイドの差分の行。</param>
    /// <param name="side">列。</param>
    /// <returns>行番号をキーにした行の内容。</returns>
    public static IReadOnlyDictionary<int, string> MapLines(IEnumerable<SideBySideRow> rows, ThreadSide side) {
        var lines = new Dictionary<int, string>();
        foreach (var row in rows) {
            var cell = side == ThreadSide.Old ? row.Left : row.Right;
            if (cell is not null) {
                lines[cell.Number] = cell.Text;
            }
        }
        return lines;
    }

    /// <summary>行範囲の内容を取り出す。</summary>
    /// <param name="lines">行番号をキーにした行の内容。</param>
    /// <param name="startLine">範囲の最初の行番号。</param>
    /// <param name="endLine">範囲の最後の行番号。</param>
    /// <returns>範囲の行。1行でも見つからなければ <see langword="null"/>。</returns>
    public static IReadOnlyList<string>? TakeSnapshot(IReadOnlyDictionary<int, string> lines, int startLine, int endLine) {
        if (startLine < 1 || endLine < startLine) {
            return null;
        }
        var snapshot = new List<string>(endLine - startLine + 1);
        for (var number = startLine; number <= endLine; number++) {
            if (!lines.TryGetValue(number, out var text)) {
                return null;
            }
            snapshot.Add(text);
        }
        return snapshot;
    }

    /// <summary>スレッドが古いコードへのコメント（outdated）か判定する。コメントした行の内容が今の同じ位置の行と違えば outdated。</summary>
    /// <param name="thread">対象のスレッド。</param>
    /// <param name="lines">スレッドの列の、行番号をキーにした今の行の内容。</param>
    /// <returns>outdated なら <see langword="true"/>。</returns>
    public static bool IsOutdated(ReviewThread thread, IReadOnlyDictionary<int, string> lines) {
        var current = TakeSnapshot(lines, thread.StartLine, thread.EndLine);
        return current is null || !current.SequenceEqual(thread.CodeSnapshot, StringComparer.Ordinal);
    }

    /// <summary>
    /// スレッドを今の差分のどの行に表示するかを決める。
    /// 元の位置の行が <see cref="ReviewThread.CodeSnapshot"/> と一致すればその位置。一致しなければ、同じ並びの行が
    /// ファイル内にちょうど1か所だけあるときに限りその位置へ付け直す（行の追加・削除でずれた場合）。
    /// 0か所、または複数か所あるときはどこに付けるか決められないので outdated とする。
    /// </summary>
    /// <param name="thread">対象のスレッド。</param>
    /// <param name="lines">スレッドの列の、行番号をキーにした今の行の内容。</param>
    /// <returns>表示する行範囲。outdated なら <see langword="null"/>。</returns>
    public static ThreadLocation? Locate(ReviewThread thread, IReadOnlyDictionary<int, string> lines) {
        if (!IsOutdated(thread, lines)) {
            return new ThreadLocation(thread.StartLine, thread.EndLine);
        }
        if (thread.CodeSnapshot.Count == 0) {
            return null;
        }
        var length = thread.CodeSnapshot.Count;
        var first = thread.CodeSnapshot[0];
        ThreadLocation? found = null;
        foreach (var (number, text) in lines) {
            if (!string.Equals(text, first, StringComparison.Ordinal)) {
                continue;
            }
            var candidate = TakeSnapshot(lines, number, number + length - 1);
            if (candidate is null || !candidate.SequenceEqual(thread.CodeSnapshot, StringComparer.Ordinal)) {
                continue;
            }
            if (found is not null) {
                return null;
            }
            found = new ThreadLocation(number, number + length - 1);
        }
        return found;
    }
}

/// <summary>スレッドを表示する今の行範囲。</summary>
/// <param name="StartLine">最初の行番号。</param>
/// <param name="EndLine">最後の行番号。</param>
public sealed record ThreadLocation(int StartLine, int EndLine);
