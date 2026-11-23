using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LocalReview.Applications;
using LocalReview.Cli.Server;

namespace LocalReview.Cli;

/// <summary>コマンドが出力する JSON を作る。Claude が読みやすいようインデントし、日本語をエスケープしない。</summary>
public static class CliOutput {
    /// <summary>出力に使うシリアライズの設定。</summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = CliJsonContext.Default,
    };

    /// <summary>スレッドの一覧を JSON にする。</summary>
    /// <param name="value">スレッドの一覧。</param>
    /// <returns>JSON。</returns>
    public static string Serialize(AgentThreadsResponse value) {
        return JsonSerializer.Serialize(value, (JsonTypeInfo<AgentThreadsResponse>)Options.GetTypeInfo(typeof(AgentThreadsResponse)));
    }

    /// <summary>配信するイベントを JSON にする。</summary>
    /// <param name="value">配信するイベント。</param>
    /// <returns>JSON。</returns>
    public static string Serialize(AgentEventsResponse value) {
        return JsonSerializer.Serialize(value, (JsonTypeInfo<AgentEventsResponse>)Options.GetTypeInfo(typeof(AgentEventsResponse)));
    }
}
