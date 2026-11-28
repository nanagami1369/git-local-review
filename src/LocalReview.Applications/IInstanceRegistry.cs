namespace LocalReview.Applications;

/// <summary>実行中のサーバーの情報。</summary>
/// <param name="ProcessId">サーバーのプロセス ID。</param>
/// <param name="Port">リッスンしているポート番号。</param>
/// <param name="Token">リクエストに添える認証トークン。</param>
public sealed record InstanceInfo(int ProcessId, int Port, string Token) {
    /// <summary>サーバーの基準 URL。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string BaseUrl => $"http://127.0.0.1:{Port}";
}

/// <summary>サーバーの登録情報を管理する。</summary>
public interface IInstanceRegistry {
    /// <summary>このサーバーが唯一のインスタンスであることを取得する。</summary>
    /// <returns>取得できたら、解放用の <see cref="IDisposable"/>。他のサーバーがすでに取得していれば <see langword="null"/>。</returns>
    IDisposable? TryAcquireServerLock();

    /// <summary>登録されているサーバーの情報を読む。</summary>
    /// <returns>サーバーの情報。登録されていなければ <see langword="null"/>。</returns>
    InstanceInfo? Read();

    /// <summary>サーバーの情報を登録する。</summary>
    /// <param name="info">登録する情報。</param>
    void Write(InstanceInfo info);

    /// <summary>サーバーの登録を消す。</summary>
    void Delete();
}
