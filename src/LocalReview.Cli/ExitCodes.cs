using System.Net;

namespace LocalReview.Cli;

/// <summary>lr コマンドの終了コード。</summary>
public static class ExitCodes {
    /// <summary>成功。</summary>
    public const int Success = 0;

    /// <summary>その他のエラー。</summary>
    public const int Error = 1;

    /// <summary>サーバーが起動していない、または git リポジトリの外で実行した。</summary>
    public const int NoServer = 2;

    /// <summary>指定した PR が存在しない。</summary>
    public const int NotFound = 3;

    /// <summary>別の lr wait がすでに待機中。</summary>
    public const int AlreadyWaiting = 4;

    /// <summary>同じ Head のアクティブな PR がすでにある。</summary>
    public const int DuplicatePull = 5;

    /// <summary>PR がアーカイブ済みで変更できない。</summary>
    public const int Archived = 6;

    /// <summary>失敗のレスポンスのメッセージを標準エラー出力に書き、ステータスコードに対応する終了コードを返す。</summary>
    /// <param name="reply">失敗のレスポンス。</param>
    /// <returns>終了コード。</returns>
    public static int ReportFailure(ServerReply reply) {
        Console.Error.WriteLine(reply.ErrorMessage());
        return reply.StatusCode switch {
            HttpStatusCode.NotFound => NotFound,
            HttpStatusCode.Locked => Archived,
            HttpStatusCode.Conflict => DuplicatePull,
            _ => Error,
        };
    }
}
