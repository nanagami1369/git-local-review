namespace LocalReview.Cli.Server;

/// <summary>サーバーの状態。lr status 用。</summary>
/// <param name="ProcessId">サーバーのプロセス ID。</param>
/// <param name="WaitingPulls">lr wait が待ち受けている PR の ID。リポジトリを問い合わせたときは、そのリポジトリの PR だけ。</param>
/// <param name="Repository">問い合わせたフォルダーを含むリポジトリの作業ツリーのルート。指定しなかった、またはリポジトリの外なら <see langword="null"/>。</param>
/// <param name="ActivePulls">そのリポジトリのアクティブな PR の数。</param>
/// <param name="RemotePulls">そのリポジトリのリモート PR の数。</param>
public sealed record StatusResponse(int ProcessId, IReadOnlyList<string> WaitingPulls, string? Repository, int ActivePulls, int RemotePulls);

/// <summary>Claude に渡す PR。</summary>
/// <param name="Id">PR の ID。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Body">Description（Markdown）。一覧では省く。</param>
/// <param name="BodyLength">Description の文字数（UTF-16 の単位）。一覧でも出す。</param>
/// <param name="Base">Base のブランチ名。</param>
/// <param name="Head">Head のブランチ名。</param>
/// <param name="State">状態。<c>active</c>、<c>remote</c>、<c>archived</c> のどれか。</param>
/// <param name="Repository">リポジトリの作業ツリーのルート（最後に起票した作業ツリー）。</param>
/// <param name="CreatedAt">起票日時。</param>
/// <param name="UpdatedAt">最後に更新した日時。</param>
public sealed record AgentPull(
    string Id,
    string Title,
    string? Body,
    int BodyLength,
    string Base,
    string Head,
    string State,
    string Repository,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>lr pr list の出力。</summary>
/// <param name="Pulls">PR。起票順。</param>
public sealed record AgentPullsResponse(IReadOnlyList<AgentPull> Pulls);

/// <summary>lr pr create の結果。</summary>
/// <param name="Pull">起票した PR。</param>
/// <param name="ArchivedSameHead">同じ Head のアーカイブ済みの PR の ID。なければ <see langword="null"/>。</param>
public sealed record AgentPullCreated(AgentPull Pull, string? ArchivedSameHead);

/// <summary>Claude に渡す PR の要約。イベントに添える。</summary>
/// <param name="Id">PR の ID。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Repository">リポジトリの作業ツリーのルート（最後に起票した作業ツリー）。</param>
public sealed record AgentPullReference(string Id, string Title, string Repository);

/// <summary>Claude に渡すイベント。</summary>
/// <param name="Type">変えた後の状態で決める。<c>pull.archived</c>、<c>pull.remote</c>、<c>pull.activated</c> のどれか。</param>
/// <param name="Pull">対象の PR。</param>
public sealed record AgentEventView(string Type, AgentPullReference Pull);

/// <summary>lr wait の出力。</summary>
/// <param name="Events">配信するイベント。</param>
public sealed record AgentEventsResponse(IReadOnlyList<AgentEventView> Events);
