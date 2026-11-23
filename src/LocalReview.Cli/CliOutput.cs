using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using LocalReview.Cli.Server;

namespace LocalReview.Cli;

/// <summary>コマンドが出力する JSON を作る。Claude が読みやすいようインデントし、日本語をエスケープしない。</summary>
public static class CliOutput {
    /// <summary>出力に使うシリアライズの設定。</summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = CliJsonContext.Default,
    };

    /// <summary>値を JSON にする。型は <see cref="CliJsonContext"/> に登録したものに限る。</summary>
    /// <typeparam name="T">値の型。</typeparam>
    /// <param name="value">JSON にする値。</param>
    /// <returns>JSON。</returns>
    public static string Serialize<T>(T value) {
        return JsonSerializer.Serialize(value, (JsonTypeInfo<T>)Options.GetTypeInfo(typeof(T)));
    }
}
