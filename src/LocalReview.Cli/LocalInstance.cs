using System.Diagnostics;
using LocalReview.Applications;
using LocalReview.Cli.Server;
using LocalReview.Infrastructure.Git;
using LocalReview.Infrastructure.IO;

namespace LocalReview.Cli;

/// <summary>コマンドから、ユーザーのサーバーを探したり起動したりする。</summary>
public static class LocalInstance {
    /// <summary>サーバーの起動を待つ上限。</summary>
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);

    /// <summary>サーバーの起動を検証する間隔。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>カレントフォルダーを含むリポジトリを探す。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>リポジトリの場所。git リポジトリの外なら <see langword="null"/>。</returns>
    public static Task<RepositoryLocation?> FindRepositoryAsync(CancellationToken cancellationToken) {
        return new GitRepositoryLocator().LocateAsync(Environment.CurrentDirectory, cancellationToken);
    }

    /// <summary>レスポンスを返すサーバーを探す。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの情報。起動していなければ <see langword="null"/>。</returns>
    public static async Task<InstanceInfo?> FindRunningAsync(CancellationToken cancellationToken) {
        var info = CreateRegistry().Read();
        if (info is null) {
            return null;
        }
        using var client = new InstanceClient(info);
        return await client.PingAsync(cancellationToken) ? info : null;
    }

    /// <summary>サーバーが起動していなければ起動する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの情報。起動できなければ <see langword="null"/>。</returns>
    public static async Task<InstanceInfo?> EnsureRunningAsync(CancellationToken cancellationToken) {
        return await FindRunningAsync(cancellationToken) ?? await StartAsync(cancellationToken);
    }

    /// <summary>サーバーをデタッチしたプロセスとして起動し、レスポンスが返るまで待つ。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>起動したサーバーの情報。サーバーが異常終了した、または時間内にレスポンスがなければ <see langword="null"/>。</returns>
    public static async Task<InstanceInfo?> StartAsync(CancellationToken cancellationToken) {
        // ShellExecute で起動すると標準入出力のハンドルを引き継がない。
        // 呼び出し元（Claude Code の Bash など）がサーバーの終了を待たずに戻れるようにするため。
        var startInfo = new ProcessStartInfo(Environment.ProcessPath!) {
            Arguments = "serve",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = new AppDirectory().Path,
        };
        Directory.CreateDirectory(startInfo.WorkingDirectory);
        using var process = Process.Start(startInfo);

        var deadline = DateTime.UtcNow + StartTimeout;
        while (DateTime.UtcNow < deadline) {
            await Task.Delay(PollInterval, cancellationToken);
            var info = await FindRunningAsync(cancellationToken);
            if (info is not null) {
                return info;
            }
            // 終了コード 0 は、同時に起動した別のサーバーに譲ったことを表す。その場合は待ち続ける。
            if (process is { HasExited: true, ExitCode: not 0 }) {
                return null;
            }
        }
        return null;
    }

    /// <summary>サーバーが起動に失敗したときのログファイルのパスを返す。</summary>
    /// <returns>ログファイルの絶対パス。</returns>
    public static string GetServerLogPath() {
        return new AppDirectory().GetFilePath(ServerLog.FileName);
    }

    /// <summary>ブラウザで開く URL を作る。トークンを添えるので、サーバーの再起動後に開いても認証が通る。</summary>
    /// <param name="instance">サーバーの情報。</param>
    /// <param name="pullId">開く PR の ID。<see langword="null"/> なら PR 一覧。</param>
    /// <returns>URL。</returns>
    public static string BuildPageUrl(InstanceInfo instance, string? pullId) {
        var path = pullId is null ? "/" : $"/pulls/{Uri.EscapeDataString(pullId)}";
        return $"{instance.BaseUrl}{path}?token={instance.Token}";
    }

    /// <summary>デフォルトのブラウザで URL を開く。</summary>
    /// <param name="url">開く URL。</param>
    public static void OpenBrowser(string url) {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>サーバーの登録情報を扱うオブジェクトを作る。</summary>
    /// <returns>登録情報を扱うオブジェクト。</returns>
    private static InstanceRegistry CreateRegistry() {
        return new InstanceRegistry(new AppDirectory());
    }
}
