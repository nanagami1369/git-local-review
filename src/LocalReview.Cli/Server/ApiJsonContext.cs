using System.Text.Json;
using System.Text.Json.Serialization;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Cli.Server;

/// <summary>エラーのレスポンス。</summary>
/// <param name="Message">ユーザーに表示するメッセージ。</param>
/// <param name="PullId">エラーに関係する PR の ID。同じ Head のアクティブな PR がすでにあるときに、その ID を入れる。</param>
public sealed record ErrorResponse(string Message, string? PullId = null);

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

/// <summary>ステータスの変更リクエスト。</summary>
/// <param name="Path">ファイルのパス。</param>
/// <param name="Status">付けるステータス。</param>
public sealed record StatusRequest(string Path, ReviewStatus Status);

/// <summary>サーバーの状態。lr status 用。</summary>
/// <param name="ProcessId">サーバーのプロセス ID。</param>
/// <param name="AgentWaiting">lr wait が待機中なら <see langword="true"/>。リポジトリを問い合わせたときは、そのリポジトリを待ち受けているか。</param>
/// <param name="Repository">問い合わせたフォルダーを含むリポジトリの作業ツリーのルート。指定しなかった、またはリポジトリの外なら <see langword="null"/>。</param>
/// <param name="ActivePulls">そのリポジトリのアクティブな PR の数。</param>
public sealed record StatusResponse(int ProcessId, bool AgentWaiting, string? Repository, int ActivePulls);

/// <summary>Claude に渡す PR。</summary>
/// <param name="Id">PR の ID。</param>
/// <param name="Title">タイトル。</param>
/// <param name="Body">Description（Markdown）。一覧では省く。</param>
/// <param name="Base">Base のブランチ名。</param>
/// <param name="Head">Head のブランチ名。</param>
/// <param name="State">状態。<c>active</c> か <c>archived</c>。</param>
/// <param name="Repository">リポジトリの作業ツリーのルート（最後に起票した作業ツリー）。</param>
/// <param name="CreatedAt">起票日時。</param>
/// <param name="UpdatedAt">最後に更新した日時。</param>
public sealed record AgentPull(
    string Id,
    string Title,
    string? Body,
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
/// <param name="Type"><c>pull.archived</c> か <c>pull.unarchived</c>。</param>
/// <param name="Pull">対象の PR。</param>
public sealed record AgentEventView(string Type, AgentPullReference Pull);

/// <summary>lr wait の出力。</summary>
/// <param name="Events">配信するイベント。</param>
public sealed record AgentEventsResponse(IReadOnlyList<AgentEventView> Events);

/// <summary>PR が起票・更新されたこと、または差分が変わった可能性があることを UI に通知するイベント。</summary>
/// <param name="PullId">PR の ID。</param>
public sealed record PullChangedEvent(string PullId);

/// <summary>lr wait の待機状態を UI に通知するイベント。</summary>
/// <param name="WaitingRepositories">lr wait が待ち受けているリポジトリのキー。</param>
public sealed record AgentStateEvent(IReadOnlyList<string> WaitingRepositories);

/// <summary>API の JSON シリアライズ情報。Native AOT のためにソース生成する。</summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(SessionResponse))]
[JsonSerializable(typeof(StatusResponse))]
[JsonSerializable(typeof(PullListResponse))]
[JsonSerializable(typeof(PullDetailResponse))]
[JsonSerializable(typeof(ResolvedRange))]
[JsonSerializable(typeof(ReviewSelection))]
[JsonSerializable(typeof(ReviewedChangeSet))]
[JsonSerializable(typeof(StatusRequest))]
[JsonSerializable(typeof(FileView))]
[JsonSerializable(typeof(PullChangedEvent))]
[JsonSerializable(typeof(AgentStateEvent))]
[JsonSerializable(typeof(AgentEventsResponse))]
[JsonSerializable(typeof(CreatePullRequest))]
[JsonSerializable(typeof(EditPullRequest))]
[JsonSerializable(typeof(AgentPull))]
[JsonSerializable(typeof(AgentPullsResponse))]
[JsonSerializable(typeof(AgentPullCreated))]
[JsonSerializable(typeof(PullRequest))]
public sealed partial class ApiJsonContext : JsonSerializerContext;

/// <summary>lr コマンドが出力する JSON のシリアライズ情報。Claude が読みやすいようインデントし、日本語をエスケープしない。</summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentEventsResponse))]
[JsonSerializable(typeof(AgentPull))]
[JsonSerializable(typeof(AgentPullsResponse))]
public sealed partial class CliJsonContext : JsonSerializerContext;
