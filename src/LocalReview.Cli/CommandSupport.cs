using LocalReview.Applications;

namespace LocalReview.Cli;

/// <summary>コマンドに共通の前処理。うまくいかなければ理由を標準エラー出力に書く。</summary>
public static class CommandSupport {
    /// <summary>カレントフォルダーを含むリポジトリを探す。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>リポジトリの場所。git リポジトリの外なら <see langword="null"/>。</returns>
    public static async Task<RepositoryLocation?> FindRepositoryAsync(CancellationToken cancellationToken) {
        var repository = await LocalInstance.FindRepositoryAsync(cancellationToken);
        if (repository is null) {
            await Console.Error.WriteLineAsync("git リポジトリの中で実行してください。");
        }
        return repository;
    }

    /// <summary>サーバーが起動していなければ起動する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの情報。起動できなければ <see langword="null"/>。</returns>
    public static async Task<InstanceInfo?> StartServerAsync(CancellationToken cancellationToken) {
        var instance = await LocalInstance.EnsureRunningAsync(cancellationToken);
        if (instance is null) {
            await Console.Error.WriteLineAsync($"サーバーを起動できませんでした。詳細: {LocalInstance.GetServerLogPath()}");
        }
        return instance;
    }

    /// <summary>起動中のサーバーに接続する。起動はしない。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーへの接続。サーバーが起動していなければ <see langword="null"/>。</returns>
    public static async Task<InstanceClient?> ConnectAsync(CancellationToken cancellationToken) {
        var instance = await LocalInstance.FindRunningAsync(cancellationToken);
        if (instance is null) {
            await Console.Error.WriteLineAsync("サーバーが起動していません。lr open で起動してください。");
            return null;
        }
        return new InstanceClient(instance);
    }
}
