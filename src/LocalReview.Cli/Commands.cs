using System.Net;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using LocalReview.Applications;
using LocalReview.Cli.Server;

namespace LocalReview.Cli;

/// <summary>lr コマンドの終了コード。</summary>
public static class ExitCodes {
    /// <summary>成功。</summary>
    public const int Success = 0;

    /// <summary>その他のエラー。</summary>
    public const int Error = 1;

    /// <summary>サーバーが起動していない、または git リポジトリの外で実行した。</summary>
    public const int NoServer = 2;

    /// <summary>指定した PR またはスレッドが存在しない。</summary>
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
            _ => Error,
        };
    }
}

/// <summary>lr のコマンド。</summary>
public sealed class Commands {
    /// <summary>レビュー画面を開く。サーバーが起動していなければ起動する。</summary>
    /// <param name="pullId">開く PR の ID（例: p-7）。省略すると PR 一覧を開く。</param>
    /// <param name="noBrowser">ブラウザを開かず、URL だけを出力する。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。PR が存在しなければ 3。</returns>
    public async Task<int> Open([Argument] string? pullId = null, bool noBrowser = false, CancellationToken cancellationToken = default) {
        var instance = await LocalInstance.EnsureRunningAsync(cancellationToken);
        if (instance is null) {
            await Console.Error.WriteLineAsync($"サーバーを起動できませんでした。詳細: {LocalInstance.GetServerLogPath()}");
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
            Console.WriteLine($"返事待ちのスレッド: {status.AwaitingThreads}");
        }
        return ExitCodes.Success;
    }

    /// <summary>スレッドを JSON で出力する。ファイルのステータスは含めない。</summary>
    /// <param name="pullId">対象の PR の ID。省略すると、このリポジトリのアクティブな PR すべてが対象。</param>
    /// <param name="open">未解決で、最後のメッセージがユーザーのスレッド（Claude の返事待ち）だけを出す。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。サーバーが起動していなければ 2、PR が存在しなければ 3。</returns>
    public async Task<int> Threads([Argument] string? pullId = null, bool open = false, CancellationToken cancellationToken = default) {
        var repository = pullId is null ? await LocalInstance.FindRepositoryAsync(cancellationToken) : null;
        if (pullId is null && repository is null) {
            return ReportNotRepository();
        }
        using var client = await ConnectAsync(cancellationToken);
        if (client is null) {
            return ExitCodes.NoServer;
        }
        var reply = await client.GetThreadsAsync(repository?.WorkTreeRoot ?? Environment.CurrentDirectory, pullId, open, cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        Console.WriteLine(CliOutput.Serialize(JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentThreadsResponse)!));
        return ExitCodes.Success;
    }

    /// <summary>
    /// 対象のリポジトリで、Claude に未配信のイベント（コメント、アーカイブなど）が来るまで待ち、来たら JSON で出力して終了する。期限はない。
    /// Claude Code ではバックグラウンドで実行し、終了したら出力を読んで返信し、もう一度実行する。
    /// </summary>
    /// <param name="repo">待ち受けるリポジトリ（の中のフォルダー）。複数のときはカンマで区切る。省略すると今のリポジトリ。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。git リポジトリの外、またはサーバーが起動していない・終了したら 2、別の lr wait が同じリポジトリを待ち受けていれば 4。</returns>
    public async Task<int> Wait(string[]? repo = null, CancellationToken cancellationToken = default) {
        var directories = repo is { Length: > 0 } ? repo.Select(Path.GetFullPath).ToList() : null;
        if (directories is null) {
            var repository = await LocalInstance.FindRepositoryAsync(cancellationToken);
            if (repository is null) {
                return ReportNotRepository();
            }
            directories = [repository.WorkTreeRoot];
        }
        using var client = await ConnectAsync(cancellationToken);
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

    /// <summary>スレッドに Claude として返信する。本文は標準入力か --message で渡す。</summary>
    /// <param name="threadId">返信するスレッドの ID（例: t-12）。</param>
    /// <param name="message">-m, 本文。省略したら標準入力から読む。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。サーバーが起動していなければ 2、スレッドがなければ 3、PR がアーカイブ済みなら 6。</returns>
    public async Task<int> Reply([Argument] string threadId, string? message = null, CancellationToken cancellationToken = default) {
        var body = message;
        if (body is null) {
            body = await StandardInput.ReadAsync(cancellationToken);
            if (body is null) {
                await Console.Error.WriteLineAsync("本文を標準入力か --message で渡してください。");
                return ExitCodes.Error;
            }
        }
        using var client = await ConnectAsync(cancellationToken);
        if (client is null) {
            return ExitCodes.NoServer;
        }
        var reply = await client.ReplyAsync(threadId, body, cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        var result = JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentReplyResponse)!;
        Console.WriteLine($"返信しました（{result.ThreadId}）");
        if (!result.AgentWaiting) {
            Console.WriteLine("注意: 待機中の lr wait がありません。次のコメントを受け取るには lr wait をバックグラウンドで起動してください。");
        }
        return ExitCodes.Success;
    }

    /// <summary>サーバー本体。lr open が内部で起動する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。</returns>
    [Hidden]
    public Task<int> Serve(CancellationToken cancellationToken = default) {
        return ServerHost.RunAsync(cancellationToken);
    }

    /// <summary>起動中のサーバーに接続する。接続できなければ理由を出力する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーへの接続。サーバーが起動していなければ <see langword="null"/>。</returns>
    private static async Task<InstanceClient?> ConnectAsync(CancellationToken cancellationToken) {
        var instance = await LocalInstance.FindRunningAsync(cancellationToken);
        if (instance is null) {
            await Console.Error.WriteLineAsync("サーバーが起動していません。lr open で起動してください。");
            return null;
        }
        return new InstanceClient(instance);
    }

    /// <summary>git リポジトリの外で実行したことを伝える。</summary>
    /// <returns>終了コード 2。</returns>
    private static int ReportNotRepository() {
        Console.Error.WriteLine("git リポジトリの中で実行してください。");
        return ExitCodes.NoServer;
    }
}

/// <summary>lr pr のコマンド。PR の起票、書き換え、取得。サーバーが起動していなければ起動する（ブラウザは開かない）。</summary>
public sealed class PullCommands {
    /// <summary>PR を起票する。オプション名は gh pr create に合わせている。</summary>
    /// <param name="baseBranch">--base, Base のブランチ。ローカルのブランチか、リモート追跡ブランチ（origin/main など）。</param>
    /// <param name="title">タイトル（1行）。</param>
    /// <param name="head">Head のブランチ。省略すると今のブランチ。</param>
    /// <param name="body">Description（Markdown）。</param>
    /// <param name="bodyFile">Description を読むファイル。- なら標準入力から読む。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。git リポジトリの外なら 2、同じ Head のアクティブな PR があれば 5。</returns>
    public async Task<int> Create(
        string baseBranch, string title, string? head = null, string? body = null, string? bodyFile = null, CancellationToken cancellationToken = default) {
        var repository = await LocalInstance.FindRepositoryAsync(cancellationToken);
        if (repository is null) {
            await Console.Error.WriteLineAsync("git リポジトリの中で実行してください。");
            return ExitCodes.NoServer;
        }
        var (text, error) = await ReadBodyAsync(body, bodyFile, cancellationToken);
        if (error is not null) {
            return error.Value;
        }
        var instance = await StartAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var reply = await client.CreatePullAsync(new CreatePullRequest(repository.WorkTreeRoot, baseBranch, head, title, text), cancellationToken);
        if (reply.StatusCode == HttpStatusCode.Conflict) {
            await Console.Error.WriteLineAsync(reply.ErrorMessage());
            return ExitCodes.DuplicatePull;
        }
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        var created = JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPullCreated)!;
        Console.WriteLine($"起票しました（{created.Pull.Id}）: {LocalInstance.BuildPageUrl(instance, created.Pull.Id)}");
        if (created.ArchivedSameHead is { } archived) {
            Console.WriteLine($"アーカイブ済みの PR {archived} が同じ Head にあります。続きなら lr pr unarchive {archived} を使えます。");
        }
        return ExitCodes.Success;
    }

    /// <summary>PR のタイトル、Description、Base を書き換える。指定したものだけ変える。</summary>
    /// <param name="pullId">PR の ID（例: p-7）。</param>
    /// <param name="title">タイトル（1行）。</param>
    /// <param name="body">Description（Markdown）。</param>
    /// <param name="bodyFile">Description を読むファイル。- なら標準入力から読む。</param>
    /// <param name="baseBranch">--base, Base のブランチ。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。PR が存在しなければ 3、アーカイブ済みなら 6。</returns>
    public async Task<int> Edit(
        [Argument] string pullId,
        string? title = null,
        string? body = null,
        string? bodyFile = null,
        string? baseBranch = null,
        CancellationToken cancellationToken = default) {
        var (text, error) = await ReadBodyAsync(body, bodyFile, cancellationToken);
        if (error is not null) {
            return error.Value;
        }
        if (title is null && text is null && baseBranch is null) {
            await Console.Error.WriteLineAsync("書き換える項目を --title、--body（--body-file）、--base のどれかで指定してください。");
            return ExitCodes.Error;
        }
        var instance = await StartAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var reply = await client.EditPullAsync(pullId, new EditPullRequest(title, text, baseBranch), cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        Console.WriteLine($"書き換えました（{pullId}）");
        return ExitCodes.Success;
    }

    /// <summary>このリポジトリの PR を JSON で出力する。Description は含めない。</summary>
    /// <param name="archived">アーカイブ済みの PR だけを出す。</param>
    /// <param name="all">状態に関係なくすべての PR を出す。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。git リポジトリの外なら 2。</returns>
    public async Task<int> List(bool archived = false, bool all = false, CancellationToken cancellationToken = default) {
        var repository = await LocalInstance.FindRepositoryAsync(cancellationToken);
        if (repository is null) {
            await Console.Error.WriteLineAsync("git リポジトリの中で実行してください。");
            return ExitCodes.NoServer;
        }
        var instance = await StartAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var state = all ? "all" : archived ? "archived" : "active";
        var reply = await client.ListPullsAsync(repository.WorkTreeRoot, state, cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        Console.WriteLine(CliOutput.Serialize(JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPullsResponse)!));
        return ExitCodes.Success;
    }

    /// <summary>アーカイブ済みの PR をアクティブに戻す。</summary>
    /// <param name="pullId">PR の ID（例: p-7）。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。PR が存在しなければ 3、同じ Head のアクティブな PR があれば 5。</returns>
    public async Task<int> Unarchive([Argument] string pullId, CancellationToken cancellationToken = default) {
        var instance = await StartAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var reply = await client.UnarchivePullAsync(pullId, cancellationToken);
        if (reply.StatusCode == HttpStatusCode.Conflict) {
            await Console.Error.WriteLineAsync(reply.ErrorMessage());
            return ExitCodes.DuplicatePull;
        }
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        Console.WriteLine($"アーカイブから戻しました（{pullId}）");
        return ExitCodes.Success;
    }

    /// <summary>PR の詳細を JSON で出力する。</summary>
    /// <param name="pullId">PR の ID（例: p-7）。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。PR が存在しなければ 3。</returns>
    public async Task<int> Show([Argument] string pullId, CancellationToken cancellationToken = default) {
        var instance = await StartAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var reply = await client.GetPullAsync(pullId, cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        Console.WriteLine(CliOutput.Serialize(JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPull)!));
        return ExitCodes.Success;
    }

    /// <summary>サーバーが起動していなければ起動する。起動できなければ理由を出力する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの情報。起動できなければ <see langword="null"/>。</returns>
    private static async Task<InstanceInfo?> StartAsync(CancellationToken cancellationToken) {
        var instance = await LocalInstance.EnsureRunningAsync(cancellationToken);
        if (instance is null) {
            await Console.Error.WriteLineAsync($"サーバーを起動できませんでした。詳細: {LocalInstance.GetServerLogPath()}");
        }
        return instance;
    }

    /// <summary>Description を --body か --body-file から読む。</summary>
    /// <param name="body">--body の値。</param>
    /// <param name="bodyFile">--body-file の値。- なら標準入力。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>Description（指定がなければ <see langword="null"/>）と、読めなかったときの終了コード。</returns>
    private static async Task<(string? Text, int? Error)> ReadBodyAsync(string? body, string? bodyFile, CancellationToken cancellationToken) {
        if (body is not null && bodyFile is not null) {
            await Console.Error.WriteLineAsync("--body と --body-file は同時に指定できません。");
            return (null, ExitCodes.Error);
        }
        if (bodyFile is null) {
            return (body, null);
        }
        if (bodyFile == "-") {
            var input = await StandardInput.ReadAsync(cancellationToken);
            if (input is null) {
                await Console.Error.WriteLineAsync("--body-file - を指定したときは、Description を標準入力で渡してください。");
                return (null, ExitCodes.Error);
            }
            return (input, null);
        }
        try {
            return (await File.ReadAllTextAsync(bodyFile, new UTF8Encoding(false), cancellationToken), null);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            await Console.Error.WriteLineAsync($"「{bodyFile}」を読めませんでした: {exception.Message}");
            return (null, ExitCodes.Error);
        }
    }
}

/// <summary>標準入力の読み取り。</summary>
public static class StandardInput {
    /// <summary>リダイレクトされた標準入力をすべて読む。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>読んだ文字列。標準入力がリダイレクトされていなければ <see langword="null"/>。</returns>
    public static async Task<string?> ReadAsync(CancellationToken cancellationToken) {
        if (!Console.IsInputRedirected) {
            return null;
        }
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        return await reader.ReadToEndAsync(cancellationToken);
    }
}
