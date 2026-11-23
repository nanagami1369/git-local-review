using System.Reflection;

namespace LocalReview.Cli.Server;

/// <summary>実行ファイルに埋め込んだ UI のファイルを配信する。</summary>
public static class EmbeddedAssets {
    /// <summary>配信するファイルと Content-Type。キーは埋め込みリソース名（<c>wwwroot/</c> からのパス）。</summary>
    private static readonly (string Resource, string Route, string ContentType)[] Assets = [
        ("wwwroot/index.html", "/", "text/html; charset=utf-8"),
        ("wwwroot/app.css", "/app.css", "text/css; charset=utf-8"),
        ("wwwroot/app.js", "/app.js", "text/javascript; charset=utf-8"),
        ("wwwroot/vendor/highlight.min.js", "/vendor/highlight.min.js", "text/javascript; charset=utf-8"),
        ("wwwroot/vendor/powershell.min.js", "/vendor/powershell.min.js", "text/javascript; charset=utf-8"),
        ("wwwroot/vendor/cshtml-razor.min.js", "/vendor/cshtml-razor.min.js", "text/javascript; charset=utf-8"),
    ];

    /// <summary>UI のファイルの配信エンドポイントを登録する。</summary>
    /// <param name="app">登録先の WebApplication。</param>
    public static void Map(WebApplication app) {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var (resource, route, contentType) in Assets) {
            var content = ReadResource(assembly, resource);
            app.MapGet(route, () => Results.Bytes(content, contentType));
            if (route == "/") {
                // PR 詳細の画面も同じ HTML で、app.js が URL から画面を切り替える。
                app.MapGet("/pulls/{id}", () => Results.Bytes(content, contentType));
            }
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
