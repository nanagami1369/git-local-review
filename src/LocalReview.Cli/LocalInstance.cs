using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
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

/// <summary>サーバーのレスポンス。</summary>
/// <param name="StatusCode">HTTP のステータスコード。</param>
/// <param name="Body">レスポンスの本文。</param>
public sealed record ServerReply(HttpStatusCode StatusCode, string Body) {
    /// <summary>成功したか。</summary>
    public bool IsSuccess => (int)StatusCode is >= 200 and < 300;

    /// <summary>エラーのレスポンスを取り出す。</summary>
    /// <returns>エラーのレスポンス。JSON でなければ本文をメッセージにしたもの。</returns>
    public ErrorResponse Error() {
        try {
            return JsonSerializer.Deserialize(Body, ApiJsonContext.Default.ErrorResponse) ?? new ErrorResponse(Body);
        } catch (JsonException) {
            return new ErrorResponse(Body);
        }
    }

    /// <summary>エラーのレスポンスからメッセージを取り出す。</summary>
    /// <returns>メッセージ。取り出せなければ本文そのもの。</returns>
    public string ErrorMessage() {
        return Error().Message;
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
    /// <param name="directory">リポジトリの状況を知りたいフォルダー。<see langword="null"/> ならサーバーの状態だけ。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの状態。</returns>
    public async Task<StatusResponse> GetStatusAsync(string? directory, CancellationToken cancellationToken) {
        var query = directory is null ? "" : $"?directory={Uri.EscapeDataString(directory)}";
        var reply = await SendAsync(HttpMethod.Get, $"/api/agent/status{query}", null, RequestTimeout, cancellationToken);
        return JsonSerializer.Deserialize(EnsureSuccess(reply), ApiJsonContext.Default.StatusResponse)!;
    }

    /// <summary>スレッドを取得する。</summary>
    /// <param name="directory">PR を指定しないときに、対象のリポジトリを決めるフォルダー。</param>
    /// <param name="pullId">対象の PR の ID。<see langword="null"/> ならリポジトリのアクティブな PR すべて。</param>
    /// <param name="awaitingOnly">Claude の返事を待っているスレッドだけにするなら <see langword="true"/>。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> GetThreadsAsync(string directory, string? pullId, bool awaitingOnly, CancellationToken cancellationToken) {
        var query = $"?directory={Uri.EscapeDataString(directory)}&open={(awaitingOnly ? "true" : "false")}";
        if (pullId is not null) {
            query += $"&pull={Uri.EscapeDataString(pullId)}";
        }
        return SendAsync(HttpMethod.Get, $"/api/agent/threads{query}", null, RequestTimeout, cancellationToken);
    }

    /// <summary>PR を起票する。</summary>
    /// <param name="request">起票のリクエスト。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> CreatePullAsync(CreatePullRequest request, CancellationToken cancellationToken) {
        var content = JsonSerializer.Serialize(request, ApiJsonContext.Default.CreatePullRequest);
        return SendAsync(HttpMethod.Post, "/api/agent/pulls", content, RequestTimeout, cancellationToken);
    }

    /// <summary>PR を書き換える。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="request">書き換えのリクエスト。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> EditPullAsync(string pullId, EditPullRequest request, CancellationToken cancellationToken) {
        var content = JsonSerializer.Serialize(request, ApiJsonContext.Default.EditPullRequest);
        return SendAsync(HttpMethod.Patch, $"/api/agent/pulls/{Uri.EscapeDataString(pullId)}", content, RequestTimeout, cancellationToken);
    }

    /// <summary>リポジトリの PR を一覧する。</summary>
    /// <param name="directory">対象のリポジトリを決めるフォルダー。</param>
    /// <param name="state">絞り込む状態。<c>active</c>、<c>archived</c>、<c>all</c>。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> ListPullsAsync(string directory, string state, CancellationToken cancellationToken) {
        var query = $"?directory={Uri.EscapeDataString(directory)}&state={state}";
        return SendAsync(HttpMethod.Get, $"/api/agent/pulls{query}", null, RequestTimeout, cancellationToken);
    }

    /// <summary>PR をアーカイブから戻す。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> UnarchivePullAsync(string pullId, CancellationToken cancellationToken) {
        return SendAsync(HttpMethod.Post, $"/api/agent/pulls/{Uri.EscapeDataString(pullId)}/unarchive", null, RequestTimeout, cancellationToken);
    }

    /// <summary>PR を取得する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> GetPullAsync(string pullId, CancellationToken cancellationToken) {
        return SendAsync(HttpMethod.Get, $"/api/agent/pulls/{Uri.EscapeDataString(pullId)}", null, RequestTimeout, cancellationToken);
    }

    /// <summary>リポジトリの集合で、Claude に未配信のイベントが来るまで待つ。期限は設けない。</summary>
    /// <param name="directories">待ち受けるリポジトリの中のフォルダー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーのレスポンス。</returns>
    public Task<ServerReply> WaitAsync(IEnumerable<string> directories, CancellationToken cancellationToken) {
        var query = string.Join('&', directories.Select(directory => $"repo={Uri.EscapeDataString(directory)}"));
        return SendAsync(HttpMethod.Get, $"/api/agent/wait?{query}", null, Timeout.InfiniteTimeSpan, cancellationToken);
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
