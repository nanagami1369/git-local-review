using System.Net;
using System.Text.Json;
using ConsoleAppFramework;
using LocalReview.Cli.Server;

namespace LocalReview.Cli;

/// <summary>lr のコマンド。</summary>
public sealed class Commands {
    /// <summary>レビュー画面を開く。サーバーが起動していなければ起動する。</summary>
    /// <param name="pullId">開く PR の ID（例: p-7）。省略すると PR 一覧を開く。</param>
    /// <param name="noBrowser">ブラウザを開かず、URL だけを出力する。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。PR が存在しなければ 3。</returns>
    public async Task<int> Open([Argument] string? pullId = null, bool noBrowser = false, CancellationToken cancellationToken = default) {
        var instance = await CommandSupport.StartServerAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        if (pullId is not null) {
            using var client = new InstanceClient(instance);
            var reply = await client.GetPullAsync(pullId, cancellationToken);
            if (!reply.IsSuccess) {
                return ExitCodes.ReportFailure(reply);
            }
        }
        var url = LocalInstance.BuildPageUrl(instance, pullId);
        Console.WriteLine($"レビュー画面: {url}");
        if (!noBrowser) {
            LocalInstance.OpenBrowser(url);
        }
        return ExitCodes.Success;
    }

    /// <summary>サーバーを終了する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。</returns>
    public async Task<int> Stop(CancellationToken cancellationToken = default) {
        var instance = await LocalInstance.FindRunningAsync(cancellationToken);
        if (instance is null) {
            Console.WriteLine("サーバーは起動していません。");
            return ExitCodes.Success;
        }
        using var client = new InstanceClient(instance);
        await client.ShutdownAsync(cancellationToken);
        Console.WriteLine("サーバーを終了しました。");
        return ExitCodes.Success;
    }

    /// <summary>サーバーの状態と、このリポジトリの PR の状況を出力する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。起動していなければ 2。</returns>
    public async Task<int> Status(CancellationToken cancellationToken = default) {
        var instance = await LocalInstance.FindRunningAsync(cancellationToken);
        if (instance is null) {
            Console.WriteLine("サーバー: 停止中（lr open で起動できます）");
            return ExitCodes.NoServer;
        }
        var repository = await LocalInstance.FindRepositoryAsync(cancellationToken);
        using var client = new InstanceClient(instance);
        var status = await client.GetStatusAsync(repository?.WorkTreeRoot, cancellationToken);
        Console.WriteLine($"サーバー: 起動中（PID {instance.ProcessId}）");
        Console.WriteLine($"URL: {instance.BaseUrl}/");
        Console.WriteLine($"lr wait: {(status.AgentWaiting ? "待機中" : "待機していません")}");
        if (status.Repository is not null) {
            Console.WriteLine($"リポジトリ: {status.Repository}");
            Console.WriteLine($"アクティブな PR: {status.ActivePulls}");
            Console.WriteLine($"リモート PR: {status.RemotePulls}");
        }
        return ExitCodes.Success;
    }

    /// <summary>
    /// 対象のリポジトリで、Claude に未配信のイベント（ユーザーによる PR の状態の変化）が来るまで待ち、来たら JSON で出力して終了する。期限はない。
    /// Claude Code ではバックグラウンドで実行し、終了したら出力を読んで対応し、アーカイブ済みでない PR が残っていればもう一度実行する。
    /// </summary>
    /// <param name="repo">待ち受けるリポジトリ（の中のフォルダー）。複数のときはカンマで区切る。省略すると今のリポジトリ。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。git リポジトリの外、またはサーバーが起動していない・終了したら 2、別の lr wait が同じリポジトリを待ち受けていれば 4。</returns>
    public async Task<int> Wait(string[]? repo = null, CancellationToken cancellationToken = default) {
        var directories = repo is { Length: > 0 } ? repo.Select(Path.GetFullPath).ToList() : null;
        if (directories is null) {
            var repository = await CommandSupport.FindRepositoryAsync(cancellationToken);
            if (repository is null) {
                return ExitCodes.NoServer;
            }
            directories = [repository.WorkTreeRoot];
        }
        using var client = await CommandSupport.ConnectAsync(cancellationToken);
        if (client is null) {
            return ExitCodes.NoServer;
        }
        ServerReply reply;
        try {
            reply = await client.WaitAsync(directories, cancellationToken);
        } catch (HttpRequestException) {
            await Console.Error.WriteLineAsync("サーバーとの接続が切れました。lr open でサーバーを起動してから、lr wait をやり直してください。");
            return ExitCodes.NoServer;
        }
        if (reply.StatusCode == HttpStatusCode.Conflict) {
            await Console.Error.WriteLineAsync("別の lr wait が同じリポジトリをすでに待ち受けています。このコマンドは不要です。");
            return ExitCodes.AlreadyWaiting;
        }
        if (reply.StatusCode == HttpStatusCode.ServiceUnavailable) {
            await Console.Error.WriteLineAsync("サーバーが終了しました。lr open でサーバーを起動してから、lr wait をやり直してください。");
            return ExitCodes.NoServer;
        }
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        var events = JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentEventsResponse)!;
        Console.WriteLine(CliOutput.Serialize(events));
        return ExitCodes.Success;
    }

    /// <summary>サーバー本体。lr open が内部で起動する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。</returns>
    [Hidden]
    public Task<int> Serve(CancellationToken cancellationToken = default) {
        return ServerHost.RunAsync(cancellationToken);
    }
}
