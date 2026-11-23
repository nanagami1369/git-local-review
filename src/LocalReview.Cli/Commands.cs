using System.Net;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using LocalReview.Applications;
using LocalReview.Cli.Server;

namespace LocalReview.Cli;

/// <summary>lr のコマンド。</summary>
public sealed class Commands {
    /// <summary>成功。</summary>
    private const int ExitSuccess = 0;

    /// <summary>その他のエラー。</summary>
    private const int ExitError = 1;

    /// <summary>サーバーが起動していない、または git リポジトリの外で実行した。</summary>
    private const int ExitNoServer = 2;

    /// <summary>指定したスレッドが存在しない。</summary>
    private const int ExitThreadNotFound = 3;

    /// <summary>別の lr wait がすでに待機中。</summary>
    private const int ExitAlreadyWaiting = 4;

    /// <summary>レビュー UI を開く。この作業ツリーのサーバーが起動していなければ起動する。</summary>
    /// <param name="noBrowser">ブラウザを開かず、URL だけを出力する。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。</returns>
    public async Task<int> Open(bool noBrowser = false, CancellationToken cancellationToken = default) {
        var workTree = await LocalInstance.FindWorkTreeAsync(cancellationToken);
        if (workTree is null) {
            return ReportNotRepository();
        }
        var instance = await LocalInstance.FindRunningAsync(workTree, cancellationToken)
            ?? await LocalInstance.StartAsync(workTree, cancellationToken);
        if (instance is null) {
            await Console.Error.WriteLineAsync($"サーバーを起動できませんでした。詳細: {LocalInstance.GetServerLogPath(workTree)}");
            return ExitError;
        }
        var url = $"{instance.BaseUrl}/?token={instance.Token}";
        Console.WriteLine($"作業ツリー: {workTree.Root}");
        Console.WriteLine($"レビュー画面: {url}");
        if (!noBrowser) {
            LocalInstance.OpenBrowser(url);
        }
        return ExitSuccess;
    }

    /// <summary>この作業ツリーのサーバーを終了する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。</returns>
    public async Task<int> Stop(CancellationToken cancellationToken = default) {
        var workTree = await LocalInstance.FindWorkTreeAsync(cancellationToken);
        if (workTree is null) {
            return ReportNotRepository();
        }
        var instance = await LocalInstance.FindRunningAsync(workTree, cancellationToken);
        if (instance is null) {
            Console.WriteLine("サーバーは起動していません。");
            return ExitSuccess;
        }
        using var client = new InstanceClient(instance);
        await client.ShutdownAsync(cancellationToken);
        Console.WriteLine("サーバーを終了しました。");
        return ExitSuccess;
    }

    /// <summary>この作業ツリーのサーバーの状態を出力する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。起動していなければ 2。</returns>
    public async Task<int> Status(CancellationToken cancellationToken = default) {
        var workTree = await LocalInstance.FindWorkTreeAsync(cancellationToken);
        if (workTree is null) {
            return ReportNotRepository();
        }
        var instance = await LocalInstance.FindRunningAsync(workTree, cancellationToken);
        Console.WriteLine($"作業ツリー: {workTree.Root}");
        if (instance is null) {
            Console.WriteLine("サーバー: 停止中（lr open で起動できます）");
            return ExitNoServer;
        }
        using var client = new InstanceClient(instance);
        var status = await client.GetStatusAsync(cancellationToken);
        Console.WriteLine($"サーバー: 起動中（PID {instance.ProcessId}）");
        Console.WriteLine($"URL: {instance.BaseUrl}/");
        Console.WriteLine($"lr wait: {(status.AgentWaiting ? "待機中" : "待機していません")}");
        Console.WriteLine($"返事待ちのスレッド: {status.AwaitingThreads}");
        return ExitSuccess;
    }

    /// <summary>スレッドを JSON で出力する。ファイルのステータスは含めない。</summary>
    /// <param name="open">未解決で、最後のメッセージがユーザーのスレッド（Claude の返事待ち）だけを出す。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。サーバーが起動していなければ 2。</returns>
    public async Task<int> Threads(bool open = false, CancellationToken cancellationToken = default) {
        using var client = await ConnectAsync(cancellationToken);
        if (client is null) {
            return ExitNoServer;
        }
        var threads = await client.GetThreadsAsync(open, cancellationToken);
        Console.WriteLine(CliOutput.Serialize(threads));
        return ExitSuccess;
    }

    /// <summary>
    /// Claude にユーザーの未配信メッセージが来るまで待ち、来たら JSON で出力して終了する。期限はない。
    /// Claude Code ではバックグラウンドで実行し、終了したら出力を読んで返信し、もう一度実行する。
    /// </summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。サーバーが起動していない・終了したら 2、別の lr wait が待機中なら 4。</returns>
    public async Task<int> Wait(CancellationToken cancellationToken = default) {
        using var client = await ConnectAsync(cancellationToken);
        if (client is null) {
            return ExitNoServer;
        }
        ServerReply reply;
        try {
            reply = await client.WaitAsync(cancellationToken);
        } catch (HttpRequestException) {
            await Console.Error.WriteLineAsync("サーバーとの接続が切れました。lr open でサーバーを起動してから、lr wait をやり直してください。");
            return ExitNoServer;
        }
        if (reply.StatusCode == HttpStatusCode.Conflict) {
            await Console.Error.WriteLineAsync("別の lr wait がすでに待機しています。このコマンドは不要です。");
            return ExitAlreadyWaiting;
        }
        if (reply.StatusCode == HttpStatusCode.ServiceUnavailable) {
            await Console.Error.WriteLineAsync("サーバーが終了しました。lr open でサーバーを起動してから、lr wait をやり直してください。");
            return ExitNoServer;
        }
        if (!reply.IsSuccess) {
            await Console.Error.WriteLineAsync(reply.ErrorMessage());
            return ExitError;
        }
        var events = JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentEventsResponse)!;
        Console.WriteLine(CliOutput.Serialize(events));
        return ExitSuccess;
    }

    /// <summary>スレッドに Claude として返信する。本文は標準入力か --message で渡す。</summary>
    /// <param name="threadId">返信するスレッドの ID（例: t-12）。</param>
    /// <param name="message">-m, 本文。省略したら標準入力から読む。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。サーバーが起動していなければ 2、スレッドがなければ 3。</returns>
    public async Task<int> Reply([Argument] string threadId, string? message = null, CancellationToken cancellationToken = default) {
        var body = message;
        if (body is null) {
            if (!Console.IsInputRedirected) {
                await Console.Error.WriteLineAsync("本文を標準入力か --message で渡してください。");
                return ExitError;
            }
            using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            body = await reader.ReadToEndAsync(cancellationToken);
        }
        using var client = await ConnectAsync(cancellationToken);
        if (client is null) {
            return ExitNoServer;
        }
        var reply = await client.ReplyAsync(threadId, body, cancellationToken);
        if (reply.StatusCode == HttpStatusCode.NotFound) {
            await Console.Error.WriteLineAsync(reply.ErrorMessage());
            return ExitThreadNotFound;
        }
        if (!reply.IsSuccess) {
            await Console.Error.WriteLineAsync(reply.ErrorMessage());
            return ExitError;
        }
        var result = JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentReplyResponse)!;
        Console.WriteLine($"返信しました（{result.ThreadId}）");
        if (!result.AgentWaiting) {
            Console.WriteLine("注意: 待機中の lr wait がありません。次のコメントを受け取るには lr wait をバックグラウンドで起動してください。");
        }
        return ExitSuccess;
    }

    /// <summary>サーバー本体。lr open が内部で起動する。</summary>
    /// <param name="root">作業ツリーのルート。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。</returns>
    [Hidden]
    public Task<int> Serve(string root, CancellationToken cancellationToken = default) {
        return ServerHost.RunAsync(root, cancellationToken);
    }

    /// <summary>この作業ツリーの起動中のサーバーに接続する。接続できなければ理由を出力する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーへの接続。git リポジトリの外か、サーバーが起動していなければ <see langword="null"/>。</returns>
    private static async Task<InstanceClient?> ConnectAsync(CancellationToken cancellationToken) {
        var workTree = await LocalInstance.FindWorkTreeAsync(cancellationToken);
        if (workTree is null) {
            ReportNotRepository();
            return null;
        }
        var instance = await LocalInstance.FindRunningAsync(workTree, cancellationToken);
        if (instance is null) {
            await Console.Error.WriteLineAsync("この作業ツリーのサーバーが起動していません。lr open で起動してください。");
            return null;
        }
        return new InstanceClient(instance);
    }

    /// <summary>git リポジトリの外で実行したことを伝える。</summary>
    /// <returns>終了コード 2。</returns>
    private static int ReportNotRepository() {
        Console.Error.WriteLine("git リポジトリの中で実行してください。");
        return ExitNoServer;
    }
}
