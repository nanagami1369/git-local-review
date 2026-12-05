using LocalReview.Models;

namespace LocalReview.Cli.Server;

/// <summary>UI の初期表示に使う情報。</summary>
/// <param name="WaitingRepositories">lr wait が待ち受けているリポジトリのキー。</param>
public sealed record SessionResponse(IReadOnlyList<string> WaitingRepositories);

/// <summary>UI の PR 一覧の1件。</summary>
/// <param name="Id">PR の ID。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Base">Base のブランチ名。</param>
/// <param name="Head">Head のブランチ名。</param>
/// <param name="State">状態。</param>
/// <param name="RepositoryKey">リポジトリを識別するキー。一覧をリポジトリごとにまとめるために使う。</param>
/// <param name="Repository">リポジトリの作業ツリーのルート（最後に起票した作業ツリー）。</param>
/// <param name="RepositoryMissing">リポジトリが見つからない（移動・削除した）なら <see langword="true"/>。</param>
/// <param name="CreatedAt">起票日時。</param>
/// <param name="UpdatedAt">最後に更新した日時。</param>
public sealed record PullSummary(
    string Id,
    string Title,
    string Base,
    string Head,
    PullState State,
    string RepositoryKey,
    string Repository,
    bool RepositoryMissing,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>UI の PR 一覧。</summary>
/// <param name="Pulls">PR。状態に関係なくすべて。</param>
public sealed record PullListResponse(IReadOnlyList<PullSummary> Pulls);

/// <summary>UI の PR 詳細のヘッダーと概要。</summary>
/// <param name="Id">PR の ID。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Body">Description（Markdown）。</param>
/// <param name="Base">Base のブランチ名。</param>
/// <param name="Head">Head のブランチ名。</param>
/// <param name="State">状態。</param>
/// <param name="RepositoryKey">リポジトリを識別するキー。lr wait がこの PR のリポジトリを待ち受けているかの判定に使う。</param>
/// <param name="Repository">リポジトリの作業ツリーのルート（最後に起票した作業ツリー）。</param>
/// <param name="CreatedAt">起票日時。</param>
/// <param name="UpdatedAt">最後に更新した日時。</param>
/// <param name="LastFile">最後に開いたファイルのパス。サーバーの再起動後に同じファイルから再開するために使う。</param>
public sealed record PullDetailResponse(
    string Id,
    string Title,
    string Body,
    string Base,
    string Head,
    PullState State,
    string RepositoryKey,
    string Repository,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? LastFile);

/// <summary>PR の状態の変更リクエスト。</summary>
/// <param name="State">変えた後の状態。</param>
public sealed record PullStateRequest(PullState State);

/// <summary>ステータスの変更リクエスト。</summary>
/// <param name="Path">ファイルのパス。</param>
/// <param name="Status">付けるステータス。</param>
public sealed record StatusRequest(string Path, ReviewStatus Status);

/// <summary>PR が起票・更新されたこと、または差分が変わった可能性があることを UI に通知するイベント。</summary>
/// <param name="PullId">PR の ID。</param>
public sealed record PullChangedEvent(string PullId);

/// <summary>lr wait の待機状態を UI に通知するイベント。</summary>
/// <param name="WaitingRepositories">lr wait が待ち受けているリポジトリのキー。</param>
public sealed record AgentStateEvent(IReadOnlyList<string> WaitingRepositories);
