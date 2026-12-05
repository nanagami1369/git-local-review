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
        Console.WriteLine($"lr wait: {(status.WaitingPulls.Count > 0 ? $"{string.Join(", ", status.WaitingPulls)} を待機中" : "待機していません")}");
        if (status.Repository is not null) {
            Console.WriteLine($"リポジトリ: {status.Repository}");
            Console.WriteLine($"アクティブな PR: {status.ActivePulls}");
            Console.WriteLine($"リモート PR: {status.RemotePulls}");
        }
        return ExitCodes.Success;
    }

    /// <summary>
    /// 指定した PR で、Claude に未配信のイベント（ユーザーによる PR の状態の変化）が来るまで待ち、来たら JSON で出力して終了する。期限はない。
    /// Claude Code ではバックグラウンドで実行し、終了したら出力を読んで対応し、待ち受けた PR にアーカイブ済みでないものが残っていればもう一度実行する。
    /// </summary>
    /// <param name="pull">待ち受ける PR の ID。複数のときはカンマで区切る。省略すると、今の作業ツリーのブランチを Head にした、アーカイブ済みでない PR。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。git リポジトリの外、またはサーバーが起動していない・終了したら 2、PR がなければ 3、別の lr wait が同じ PR を待ち受けていれば 4。</returns>
    public async Task<int> Wait(string[]? pull = null, CancellationToken cancellationToken = default) {
        using var client = await CommandSupport.ConnectAsync(cancellationToken);
        if (client is null) {
            return ExitCodes.NoServer;
        }
        var (pullIds, notFoundCode) = pull is { Length: > 0 } ? (pull.ToList(), ExitCodes.Success) : await FindCurrentPullAsync(client, cancellationToken);
        if (pullIds is null) {
            return notFoundCode;
        }
        ServerReply reply;
        try {
            reply = await client.WaitAsync(pullIds, cancellationToken);
        } catch (HttpRequestException) {
            await Console.Error.WriteLineAsync("サーバーとの接続が切れました。lr open でサーバーを起動してから、lr wait をやり直してください。");
            return ExitCodes.NoServer;
        }
        if (reply.StatusCode == HttpStatusCode.Conflict) {
            await Console.Error.WriteLineAsync("別の lr wait が同じ PR をすでに待ち受けています。このコマンドは不要です。");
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

    /// <summary>今の作業ツリーのブランチを Head にした、アーカイブ済みでない PR を探す。worktree ごとにセッションを分けていれば、そのセッションの PR になる。</summary>
    /// <param name="client">サーバーへの接続。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR の ID の一覧。見つからなければ、理由を標準エラーに書き、一覧を <see langword="null"/> にして終了コードを添える（git リポジトリの外なら 2、PR がなければ 3）。</returns>
    private static async Task<(List<string>? PullIds, int ExitCode)> FindCurrentPullAsync(InstanceClient client, CancellationToken cancellationToken) {
        var repository = await CommandSupport.FindRepositoryAsync(cancellationToken);
        if (repository is null) {
            return (null, ExitCodes.NoServer);
        }
        if (repository.CurrentBranch is null) {
            await Console.Error.WriteLineAsync("今の作業ツリーはブランチをチェックアウトしていません（detached HEAD）。--pull で待ち受ける PR を指定してください。");
            return (null, ExitCodes.NotFound);
        }
        var reply = await client.ListPullsAsync(repository.WorkTreeRoot, "open", cancellationToken);
        if (!reply.IsSuccess) {
            return (null, ExitCodes.ReportFailure(reply));
        }
        var current = JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPullsResponse)!.Pulls
            .SingleOrDefault(item => string.Equals(item.Head, repository.CurrentBranch, StringComparison.Ordinal));
        if (current is null) {
            await Console.Error.WriteLineAsync($"ブランチ「{repository.CurrentBranch}」を Head にした PR がありません。--pull で待ち受ける PR を指定してください。");
            return (null, ExitCodes.NotFound);
        }
        return ([current.Id], ExitCodes.Success);
    }

    /// <summary>サーバー本体。lr open が内部で起動する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。</returns>
    [Hidden]
    public Task<int> Serve(CancellationToken cancellationToken = default) {
        return ServerHost.RunAsync(cancellationToken);
    }
}
