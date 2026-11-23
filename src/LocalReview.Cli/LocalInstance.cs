using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Net.Http.Headers;
using LocalReview.Applications;
using LocalReview.Cli.Server;
using LocalReview.Infrastructure.Git;
using LocalReview.Infrastructure.IO;

namespace LocalReview.Cli;

/// <summary>コマンドから、この作業ツリーのサーバーを探したり起動したりする。</summary>
public static class LocalInstance {
    /// <summary>サーバーの起動を待つ上限。</summary>
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(15);

    /// <summary>サーバーの起動を検証する間隔。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>カレントディレクトリを含む作業ツリーを探す。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>作業ツリー。git リポジトリの外なら <see langword="null"/>。</returns>
    public static async Task<WorkTree?> FindWorkTreeAsync(CancellationToken cancellationToken) {
        var root = await new GitWorkTreeLocator().FindRootAsync(Environment.CurrentDirectory, cancellationToken);
        return root is null ? null : new WorkTree(root);
    }

    /// <summary>この作業ツリーの、レスポンスを返すサーバーを探す。</summary>
    /// <param name="workTree">対象の作業ツリー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの情報。起動していなければ <see langword="null"/>。</returns>
    public static async Task<InstanceInfo?> FindRunningAsync(WorkTree workTree, CancellationToken cancellationToken) {
        var info = CreateRegistry(workTree).Read();
        if (info is null) {
            return null;
        }
        using var client = new InstanceClient(info);
        return await client.PingAsync(cancellationToken) ? info : null;
    }

    /// <summary>サーバーをデタッチしたプロセスとして起動し、レスポンスが返るまで待つ。</summary>
    /// <param name="workTree">対象の作業ツリー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>起動したサーバーの情報。サーバーが異常終了した、または時間内にレスポンスがなければ <see langword="null"/>。</returns>
    public static async Task<InstanceInfo?> StartAsync(WorkTree workTree, CancellationToken cancellationToken) {
        // ShellExecute で起動すると標準入出力のハンドルを引き継がない。
        // 呼び出し元（Claude Code の Bash など）がサーバーの終了を待たずに戻れるようにするため。
        var startInfo = new ProcessStartInfo(Environment.ProcessPath!) {
            Arguments = $"serve --root {QuoteArgument(workTree.Root)}",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = workTree.Root,
        };
        using var process = Process.Start(startInfo);

        var deadline = DateTime.UtcNow + StartTimeout;
        while (DateTime.UtcNow < deadline) {
            await Task.Delay(PollInterval, cancellationToken);
            var info = await FindRunningAsync(workTree, cancellationToken);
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
    /// <param name="workTree">対象の作業ツリー。</param>
    /// <returns>ログファイルの絶対パス。</returns>
    public static string GetServerLogPath(WorkTree workTree) {
        return new InstanceDirectory(workTree).GetFilePath(ServerHost.LogFileName);
    }

    /// <summary>デフォルトのブラウザで URL を開く。</summary>
    /// <param name="url">開く URL。</param>
    public static void OpenBrowser(string url) {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>作業ツリーの登録情報を扱うオブジェクトを作る。</summary>
    /// <param name="workTree">対象の作業ツリー。</param>
    /// <returns>登録情報を扱うオブジェクト。</returns>
    private static InstanceRegistry CreateRegistry(WorkTree workTree) {
        return new InstanceRegistry(new InstanceDirectory(workTree));
    }

    /// <summary>コマンドライン引数として渡せるよう二重引用符で囲む。末尾の <c>\</c> は引用符をエスケープしないよう重ねる。</summary>
    /// <param name="value">囲む値。Windows のパスなので <c>"</c> は含まない。</param>
    /// <returns>囲んだ値。</returns>
    private static string QuoteArgument(string value) {
        var escaped = value.EndsWith('\\') ? $"{value}\\" : value;
        return $"\"{escaped}\"";
    }
}

/// <summary>サーバーのレスポンス。</summary>
/// <param name="StatusCode">HTTP のステータスコード。</param>
/// <param name="Body">レスポンスの本文。</param>
public sealed record ServerReply(HttpStatusCode StatusCode, string Body) {
    /// <summary>成功したか。</summary>
    public bool IsSuccess => (int)StatusCode is >= 200 and < 300;

    /// <summary>エラーのレスポンスからメッセージを取り出す。</summary>
    /// <returns>メッセージ。取り出せなければ本文そのもの。</returns>
    public string ErrorMessage() {
        try {
            return JsonSerializer.Deserialize(Body, ApiJsonContext.Default.ErrorResponse)?.Message ?? Body;
        } catch (JsonException) {
            return Body;
        }
    }
}

/// <summary>コマンドからサーバーへリクエストを送る。</summary>
public sealed class InstanceClient : IDisposable {
    /// <summary>通常のリクエストのタイムアウト。</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>リクエストに使う HTTP クライアント。</summary>
    private readonly HttpClient _http;

    /// <summary>サーバーへの接続を用意する。</summary>
    /// <param name="info">接続先のサーバー。</param>
    public InstanceClient(InstanceInfo info) {
        // タイムアウトはリクエストごとに決める。lr wait はユーザーが書くまでレスポンスを待ち続けるため。
        _http = new HttpClient {
            BaseAddress = new Uri(info.BaseUrl),
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", info.Token);
    }

    /// <summary>サーバーがレスポンスを返すか検証する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>レスポンスがあれば <see langword="true"/>。</returns>
    public async Task<bool> PingAsync(CancellationToken cancellationToken) {
        try {
            var reply = await SendAsync(HttpMethod.Get, "/api/agent/status", null, TimeSpan.FromSeconds(5), cancellationToken);
            return reply.IsSuccess;
        } catch (HttpRequestException) {
            return false;
        } catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) {
            return false;
        }
    }

    /// <summary>サーバーの状態を取得する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの状態。</returns>
    public async Task<StatusResponse> GetStatusAsync(CancellationToken cancellationToken) {
        var reply = await SendAsync(HttpMethod.Get, "/api/agent/status", null, RequestTimeout, cancellationToken);
        return JsonSerializer.Deserialize(EnsureSuccess(reply), ApiJsonContext.Default.StatusResponse)!;
    }

    /// <summary>スレッドを取得する。</summary>
    /// <param name="awaitingOnly">Claude の返事を待っているスレッドだけにするなら <see langword="true"/>。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>スレッド。</returns>
    public async Task<AgentThreadsResponse> GetThreadsAsync(bool awaitingOnly, CancellationToken cancellationToken) {
        var path = awaitingOnly ? "/api/agent/threads?open=true" : "/api/agent/threads";
        var reply = await SendAsync(HttpMethod.Get, path, null, RequestTimeout, cancellationToken);
        return JsonSerializer.Deserialize(EnsureSuccess(reply), ApiJsonContext.Default.AgentThreadsResponse)!;
    }

    /// <summary>Claude にユーザーの未配信メッセージが来るまで待つ。期限は設けない。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> WaitAsync(CancellationToken cancellationToken) {
        return SendAsync(HttpMethod.Get, "/api/agent/wait", null, Timeout.InfiniteTimeSpan, cancellationToken);
    }

    /// <summary>スレッドに Claude として返信する。</summary>
    /// <param name="threadId">スレッドの ID。</param>
    /// <param name="body">本文。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> ReplyAsync(string threadId, string body, CancellationToken cancellationToken) {
        var content = JsonSerializer.Serialize(new MessageRequest(body), ApiJsonContext.Default.MessageRequest);
        return SendAsync(HttpMethod.Post, $"/api/agent/threads/{Uri.EscapeDataString(threadId)}/reply", content, RequestTimeout, cancellationToken);
    }

    /// <summary>サーバーにシャットダウンをリクエストする。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>リクエストの完了を表すタスク。</returns>
    public async Task ShutdownAsync(CancellationToken cancellationToken) {
        EnsureSuccess(await SendAsync(HttpMethod.Post, "/api/agent/shutdown", null, RequestTimeout, cancellationToken));
    }

    /// <inheritdoc/>
    public void Dispose() {
        _http.Dispose();
    }

    /// <summary>リクエストを送り、レスポンスの本文まで読む。</summary>
    /// <param name="method">HTTP メソッド。</param>
    /// <param name="path">リクエストパス。</param>
    /// <param name="json">送る JSON。なければ <see langword="null"/>。</param>
    /// <param name="timeout">タイムアウトまでの時間。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    private async Task<ServerReply> SendAsync(HttpMethod method, string path, string? json, TimeSpan timeout, CancellationToken cancellationToken) {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        using var request = new HttpRequestMessage(method, path);
        if (json is not null) {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        using var response = await _http.SendAsync(request, timeoutSource.Token);
        var body = await response.Content.ReadAsStringAsync(timeoutSource.Token);
        return new ServerReply(response.StatusCode, body);
    }

    /// <summary>成功のレスポンスなら本文を返し、失敗ならメッセージ付きの例外にする。</summary>
    /// <param name="reply">サーバーのレスポンス。</param>
    /// <returns>レスポンスの本文。</returns>
    /// <exception cref="ReviewException">失敗のレスポンスのとき。</exception>
    private static string EnsureSuccess(ServerReply reply) {
        return reply.IsSuccess ? reply.Body : throw new ReviewException(reply.ErrorMessage());
    }
}
