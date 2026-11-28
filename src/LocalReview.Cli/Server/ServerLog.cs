using LocalReview.Infrastructure.IO;

namespace LocalReview.Cli.Server;

/// <summary>サーバーのログファイルへの書き込み。</summary>
public static class ServerLog {
    /// <summary>起動の失敗や、監視の停止を記録するログファイル名。</summary>
    public const string FileName = "server.log";

    /// <summary>ログを1件書く。書けなくてもサーバーは止めない。</summary>
    /// <param name="directory">ログを書くフォルダー。</param>
    /// <param name="message">内容。</param>
    public static void Write(AppDirectory directory, string message) {
        try {
            File.AppendAllText(directory.GetFilePath(FileName), $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}");
        } catch (IOException) {
            // ログを書けないだけなので無視する。
        } catch (UnauthorizedAccessException) {
            // ログを書けないだけなので無視する。
        }
    }
}
