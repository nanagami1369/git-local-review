using System.Text.Json;
using System.Text.Json.Serialization;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Cli.Server;

/// <summary>エラーのレスポンス。</summary>
/// <param name="Message">ユーザーに表示するメッセージ。</param>
public sealed record ErrorResponse(string Message);

/// <summary>UI の初期表示に使う情報。</summary>
/// <param name="WorkTreeName">作業ツリーの名前。</param>
/// <param name="WorkTreeRoot">作業ツリーのルート。</param>
/// <param name="AgentWaiting">lr wait が待機中なら <see langword="true"/>。</param>
/// <param name="LastFile">最後に開いたファイルのパス。サーバーの再起動後に同じファイルから再開するために使う。</param>
public sealed record SessionResponse(string WorkTreeName, string WorkTreeRoot, bool AgentWaiting, string? LastFile);

/// <summary>ステータスの変更リクエスト。</summary>
/// <param name="Path">ファイルのパス。</param>
/// <param name="Status">付けるステータス。</param>
public sealed record StatusRequest(string Path, ReviewStatus Status);

/// <summary>スレッドの作成リクエスト。</summary>
/// <param name="Path">ファイルのパス。</param>
/// <param name="Side">コメントする列。</param>
/// <param name="StartLine">範囲の最初の行番号。</param>
/// <param name="EndLine">範囲の最後の行番号。</param>
/// <param name="Body">最初のメッセージの本文。</param>
public sealed record CreateThreadRequest(string Path, ThreadSide Side, int StartLine, int EndLine, string Body);

/// <summary>メッセージの追加リクエスト。</summary>
/// <param name="Body">本文。</param>
public sealed record MessageRequest(string Body);

/// <summary>サーバーの状態。lr status 用。</summary>
/// <param name="WorkTreeRoot">作業ツリーのルート。</param>
/// <param name="ProcessId">サーバーのプロセス ID。</param>
/// <param name="AgentWaiting">lr wait が待機中なら <see langword="true"/>。</param>
/// <param name="AwaitingThreads">Claude の返事を待っているスレッドの数。</param>
public sealed record StatusResponse(string WorkTreeRoot, int ProcessId, bool AgentWaiting, int AwaitingThreads);

/// <summary>スレッドが変わったことを UI に通知するイベント。</summary>
/// <param name="Path">変わったスレッドのファイルのパス。</param>
public sealed record ThreadsChangedEvent(string Path);

/// <summary>lr wait の待機状態を UI に通知するイベント。</summary>
/// <param name="Waiting">待機中なら <see langword="true"/>。</param>
public sealed record AgentStateEvent(bool Waiting);

/// <summary>API の JSON シリアライズ情報。Native AOT のためにソース生成する。</summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(SessionResponse))]
[JsonSerializable(typeof(StatusResponse))]
[JsonSerializable(typeof(ResolvedRange))]
[JsonSerializable(typeof(ReviewSelection))]
[JsonSerializable(typeof(ReviewedChangeSet))]
[JsonSerializable(typeof(StatusRequest))]
[JsonSerializable(typeof(FileView))]
[JsonSerializable(typeof(ReviewFileView))]
[JsonSerializable(typeof(ReviewThread))]
[JsonSerializable(typeof(CreateThreadRequest))]
[JsonSerializable(typeof(MessageRequest))]
[JsonSerializable(typeof(ThreadsChangedEvent))]
[JsonSerializable(typeof(AgentStateEvent))]
[JsonSerializable(typeof(AgentThreadsResponse))]
[JsonSerializable(typeof(AgentEventsResponse))]
[JsonSerializable(typeof(AgentReplyResponse))]
[JsonSerializable(typeof(IReadOnlyList<BranchCandidate>))]
public sealed partial class ApiJsonContext : JsonSerializerContext;

/// <summary>lr コマンドが出力する JSON のシリアライズ情報。Claude が読みやすいようインデントし、日本語をエスケープしない。</summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    WriteIndented = true)]
[JsonSerializable(typeof(AgentThreadsResponse))]
[JsonSerializable(typeof(AgentEventsResponse))]
public sealed partial class CliJsonContext : JsonSerializerContext;
