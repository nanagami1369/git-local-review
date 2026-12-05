using System.Text.Json;
using System.Text.Json.Serialization;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Cli.Server;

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
[JsonSerializable(typeof(PullStateRequest))]
[JsonSerializable(typeof(AppSettings))]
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
