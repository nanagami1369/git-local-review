using System.Reflection;

namespace LocalReview.Cli.Server;

/// <summary>実行ファイルに埋め込んだ UI のファイルを配信する。</summary>
public static class EmbeddedAssets {
    /// <summary>UI のファイルの埋め込みリソース名の接頭辞。リソース名から除いた残りが配信するパスになる。</summary>
    private const string ResourcePrefix = "wwwroot/";

    /// <summary>画面の HTML の埋め込みリソース名。</summary>
    private const string PageResource = "wwwroot/index.html";

    /// <summary>配信するファイルの拡張子と Content-Type。ここにない拡張子のファイルは配信しない。</summary>
    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase) {
        [".html"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
    };

    /// <summary>UI のファイルの配信エンドポイントを登録する。<c>wwwroot</c> に置いたファイルをすべて、同じパスで配信する。</summary>
    /// <param name="app">登録先の WebApplication。</param>
    public static void Map(WebApplication app) {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var resource in assembly.GetManifestResourceNames()) {
            if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal)) { continue; }
            if (!ContentTypes.TryGetValue(Path.GetExtension(resource), out var contentType)) { continue; }
            var content = ReadResource(assembly, resource);
            if (resource == PageResource) {
                // PR 一覧と PR 詳細は同じ HTML で、スクリプトが URL から画面を切り替える。
                app.MapGet("/", () => Results.Bytes(content, contentType));
                app.MapGet("/pulls/{id}", () => Results.Bytes(content, contentType));
                continue;
            }
            app.MapGet($"/{resource[ResourcePrefix.Length..]}", () => Results.Bytes(content, contentType));
        }
        // アイコンは用意しない。ブラウザがリクエストしたときに 404 をコンソールへ出さないよう空で返す。
        app.MapGet("/favicon.ico", () => Results.NoContent());
    }

    /// <summary>埋め込みリソースを読む。</summary>
    /// <param name="assembly">リソースを含むアセンブリ。</param>
    /// <param name="name">リソース名。</param>
    /// <returns>リソースの内容。</returns>
    /// <exception cref="InvalidOperationException">リソースが見つからないとき。</exception>
    private static byte[] ReadResource(Assembly assembly, string name) {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"埋め込みリソース {name} が見つかりません。");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
