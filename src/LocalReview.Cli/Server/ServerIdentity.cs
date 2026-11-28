using System.Security.Cryptography;

namespace LocalReview.Cli.Server;

/// <summary>このサーバーの接続先の情報。起動後に確定する。</summary>
public sealed class ServerIdentity {
    /// <summary>リッスンしているポート番号。</summary>
    public int Port { get; private set; }

    /// <summary>リクエストに添える認証トークン。</summary>
    public string Token { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>受け付ける <c>Host</c> ヘッダーの値。</summary>
    public string ExpectedHost => $"127.0.0.1:{Port}";

    /// <summary>受け付ける <c>Origin</c> ヘッダーの値。</summary>
    public string ExpectedOrigin => $"http://{ExpectedHost}";

    /// <summary>リッスンを始めたポート番号を記録する。</summary>
    /// <param name="port">ポート番号。</param>
    public void SetPort(int port) {
        Port = port;
    }
}
