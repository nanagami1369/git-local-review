using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Cli.Server;

/// <summary>API のエンドポイント。UI 向けは <c>/api/ui</c>、Claude 向け（lr コマンド）は <c>/api/agent</c>。</summary>
public static class ApiEndpoints {
    /// <summary>SSE の接続を保つために空のコメントを送る間隔。</summary>
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(20);

    /// <summary>API のエンドポイントを登録する。</summary>
    /// <param name="app">登録先の WebApplication。</param>
    public static void Map(WebApplication app) {
        var ui = app.MapGroup("/api/ui");
        ui.MapGet("/session", (AgentInbox inbox) => new SessionResponse(inbox.WaitingRepositories()));
        ui.MapGet("/pulls", ListPullsAsync);
        ui.MapGet("/pulls/{id}", GetPullAsync);
        ui.MapPost("/pulls/{id}/archive", (string id, PullService pulls, CancellationToken cancellationToken) =>
            pulls.ArchiveAsync(id, cancellationToken));
        ui.MapPost("/pulls/{id}/unarchive", (string id, PullService pulls, CancellationToken cancellationToken) =>
            pulls.UnarchiveAsync(id, MessageAuthor.Human, cancellationToken));
        ui.MapGet("/pulls/{id}/range", async (string id, PullService pulls, RangeService service, CancellationToken cancellationToken) =>
            await service.GetCurrentAsync(await pulls.GetAsync(id, cancellationToken), cancellationToken));
        ui.MapPut("/pulls/{id}/range", (string id, ReviewSelection selection, RangeService service, CancellationToken cancellationToken) =>
            service.ChangeAsync(id, selection, cancellationToken));
        ui.MapPost("/pulls/{id}/range/reset", (string id, RangeService service, CancellationToken cancellationToken) =>
            service.ResetAsync(id, cancellationToken));
        ui.MapGet("/pulls/{id}/changes", (string id, ReviewStatusService service, CancellationToken cancellationToken) =>
            service.GetChangesAsync(id, cancellationToken));
        ui.MapPut("/pulls/{id}/status", (string id, StatusRequest request, ReviewStatusService service, CancellationToken cancellationToken) =>
            service.SetStatusAsync(id, request.Path, request.Status, cancellationToken));
        ui.MapGet("/pulls/{id}/file", (string id, string path, ThreadService service, CancellationToken cancellationToken) =>
            service.GetFileAsync(id, path, cancellationToken));
        ui.MapPost("/pulls/{id}/threads", (string id, CreateThreadRequest request, ThreadService service, CancellationToken cancellationToken) =>
            service.CreateAsync(id, request.Path, request.Side, request.StartLine, request.EndLine, request.Body, cancellationToken));
        ui.MapPost("/threads/{id}/messages", (string id, MessageRequest request, ThreadService service, CancellationToken cancellationToken) =>
            service.AddHumanMessageAsync(id, request.Body, cancellationToken));
        ui.MapPost("/threads/{id}/resolve", (string id, ThreadService service, CancellationToken cancellationToken) => service.SetResolvedAsync(id, true, cancellationToken));
        ui.MapPost("/threads/{id}/reopen", (string id, ThreadService service, CancellationToken cancellationToken) => service.SetResolvedAsync(id, false, cancellationToken));
        ui.MapGet("/events", StreamEventsAsync);
        ui.MapPost("/shutdown", Shutdown);

        // Claude 向けエンドポイント。ファイルのステータスを返すものは作らない。
        var agent = app.MapGroup("/api/agent");
        agent.MapGet("/status", GetStatusAsync);
        agent.MapPost("/pulls", CreatePullAsync);
        agent.MapPatch("/pulls/{id}", async (string id, EditPullRequest request, PullService pulls, ThreadService threads, CancellationToken cancellationToken) =>
            ToAgentPull(await pulls.EditAsync(id, request, cancellationToken), await threads.CountByPullAsync(cancellationToken), includeBody: true));
        agent.MapGet("/pulls", ListAgentPullsAsync);
        agent.MapPost("/pulls/{id}/unarchive", async (string id, PullService pulls, ThreadService threads, CancellationToken cancellationToken) =>
            ToAgentPull(await pulls.UnarchiveAsync(id, MessageAuthor.Agent, cancellationToken), await threads.CountByPullAsync(cancellationToken), includeBody: false));
        agent.MapGet("/pulls/{id}", async (string id, PullService pulls, ThreadService threads, CancellationToken cancellationToken) =>
            ToAgentPull(await pulls.GetAsync(id, cancellationToken), await threads.CountByPullAsync(cancellationToken), includeBody: true));
        agent.MapGet("/threads", ListAgentThreadsAsync);
        agent.MapGet("/wait", WaitAsync);
        agent.MapPost("/threads/{id}/reply", (string id, MessageRequest request, ThreadService service, CancellationToken cancellationToken) =>
            service.AddAgentReplyAsync(id, request.Body, cancellationToken));
        agent.MapPost("/shutdown", Shutdown);
    }

    /// <summary>UI の PR 一覧を返す。状態に関係なくすべて返し、UI がタブで分ける。</summary>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="threads">スレッドサービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR 一覧。</returns>
    private static async Task<PullListResponse> ListPullsAsync(PullService pulls, ThreadService threads, CancellationToken cancellationToken) {
        var counts = await threads.CountByPullAsync(cancellationToken);
        var summaries = (await pulls.ListAsync(cancellationToken)).Select(pull => new PullSummary(
            pull.Id,
            pull.Title,
            pull.Base,
            pull.Head,
            pull.State,
            pull.RepositoryKey,
            pull.WorkTreeRoot,
            !Directory.Exists(pull.CommonDirectory),
            pull.CreatedAt,
            pull.UpdatedAt,
            counts.GetValueOrDefault(pull.Id, ThreadCounts.None).AwaitingHuman)).ToList();
        return new PullListResponse(summaries);
    }

    /// <summary>UI の PR 詳細を返す。</summary>
    /// <param name="id">PR の ID。</param>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="stateStore">レビューのステートのストア。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR 詳細。</returns>
    private static async Task<PullDetailResponse> GetPullAsync(string id, PullService pulls, IReviewStateStore stateStore, CancellationToken cancellationToken) {
        var pull = await pulls.GetAsync(id, cancellationToken);
        var lastFile = await stateStore.LoadLastFileAsync(id, cancellationToken);
        return new PullDetailResponse(
            pull.Id, pull.Title, pull.Body, pull.Base, pull.Head, pull.State, pull.RepositoryKey, pull.WorkTreeRoot, pull.CreatedAt, pull.UpdatedAt, lastFile);
    }

    /// <summary>lr status 用に、サーバーの状態と、指定したフォルダーのリポジトリの PR の状況を返す。</summary>
    /// <param name="directory">lr コマンドのカレントフォルダー。省略したらリポジトリの情報を返さない。</param>
    /// <param name="inbox">Claude へのメッセージ配信。</param>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="threads">スレッドサービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの状態。</returns>
    private static async Task<StatusResponse> GetStatusAsync(
        string? directory, AgentInbox inbox, PullService pulls, ThreadService threads, CancellationToken cancellationToken) {
        if (string.IsNullOrEmpty(directory)) {
            return new StatusResponse(Environment.ProcessId, inbox.WaitingRepositories().Count > 0, null, 0, 0);
        }
        var location = await pulls.LocateAsync(directory, cancellationToken);
        var active = (await pulls.ListAsync(cancellationToken))
            .Where(pull => pull.State == PullState.Active && string.Equals(pull.RepositoryKey, location.Key, StringComparison.Ordinal))
            .Select(pull => pull.Id)
            .ToHashSet(StringComparer.Ordinal);
        var awaiting = await threads.CountAwaitingAgentAsync(active, cancellationToken);
        return new StatusResponse(Environment.ProcessId, inbox.IsWaiting(location.Key), location.WorkTreeRoot, active.Count, awaiting);
    }

    /// <summary>lr pr create 用に PR を起票する。</summary>
    /// <param name="request">起票のリクエスト。</param>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>起票した PR。同じ Head のアクティブな PR があれば 409 とその ID。</returns>
    private static async Task<IResult> CreatePullAsync(CreatePullRequest request, PullService pulls, CancellationToken cancellationToken) {
        var result = await pulls.CreateAsync(request, cancellationToken);
        if (result.Duplicate is { } duplicate) {
            return Results.Json(
                new ErrorResponse($"Head が「{duplicate.Head}」のアクティブな PR {duplicate.Id} がすでにあります。書き換えるには lr pr edit {duplicate.Id} を使ってください。", duplicate.Id),
                ApiJsonContext.Default.ErrorResponse,
                statusCode: StatusCodes.Status409Conflict);
        }
        var created = new AgentPullCreated(ToAgentPull(result.Pull!, new Dictionary<string, ThreadCounts>(), includeBody: true), result.ArchivedSameHead?.Id);
        return Results.Json(created, ApiJsonContext.Default.AgentPullCreated, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>lr pr list 用に、指定したフォルダーのリポジトリの PR を返す。</summary>
    /// <param name="directory">lr コマンドのカレントフォルダー。</param>
    /// <param name="state">絞り込む状態。<c>active</c>（既定）、<c>archived</c>、<c>all</c>。</param>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="threads">スレッドサービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR の一覧。Description は省く。</returns>
    private static async Task<AgentPullsResponse> ListAgentPullsAsync(
        string directory, string? state, PullService pulls, ThreadService threads, CancellationToken cancellationToken) {
        var location = await pulls.LocateAsync(directory, cancellationToken);
        var counts = await threads.CountByPullAsync(cancellationToken);
        var filtered = (await pulls.ListAsync(cancellationToken))
            .Where(pull => string.Equals(pull.RepositoryKey, location.Key, StringComparison.Ordinal))
            .Where(pull => state switch {
                "all" => true,
                "archived" => pull.State == PullState.Archived,
                _ => pull.State == PullState.Active,
            })
            .Select(pull => ToAgentPull(pull, counts, includeBody: false))
            .ToList();
        return new AgentPullsResponse(filtered);
    }

    /// <summary>lr threads 用にスレッドを返す。PR を指定しなければ、指定したフォルダーのリポジトリのアクティブな PR すべてが対象。</summary>
    /// <param name="directory">lr コマンドのカレントフォルダー。<paramref name="pull"/> を指定したときは使わない。</param>
    /// <param name="pull">対象の PR の ID。</param>
    /// <param name="open">Claude の返事を待っているスレッドだけにするなら <see langword="true"/>。</param>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="threads">スレッドサービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>スレッド。</returns>
    private static async Task<AgentThreadsResponse> ListAgentThreadsAsync(
        string? directory, string? pull, bool? open, PullService pulls, ThreadService threads, CancellationToken cancellationToken) {
        HashSet<string> pullIds;
        if (!string.IsNullOrEmpty(pull)) {
            pullIds = [(await pulls.GetAsync(pull, cancellationToken)).Id];
        } else {
            var location = await pulls.LocateAsync(directory ?? "", cancellationToken);
            pullIds = (await pulls.ListAsync(cancellationToken))
                .Where(item => item.State == PullState.Active && string.Equals(item.RepositoryKey, location.Key, StringComparison.Ordinal))
                .Select(item => item.Id)
                .ToHashSet(StringComparer.Ordinal);
        }
        return await threads.ListForAgentAsync(pullIds, open ?? false, cancellationToken);
    }

    /// <summary>PR を Claude 向けの形式にする。</summary>
    /// <param name="pull">PR。</param>
    /// <param name="counts">PR ごとのスレッドの件数。</param>
    /// <param name="includeBody">Description を含めるなら <see langword="true"/>。</param>
    /// <returns>Claude に渡す PR。</returns>
    private static AgentPull ToAgentPull(PullRequest pull, IReadOnlyDictionary<string, ThreadCounts> counts, bool includeBody) {
        var count = counts.GetValueOrDefault(pull.Id, ThreadCounts.None);
        return new AgentPull(
            pull.Id,
            pull.Title,
            includeBody ? pull.Body : null,
            pull.Base,
            pull.Head,
            pull.State == PullState.Active ? "active" : "archived",
            pull.WorkTreeRoot,
            pull.CreatedAt,
            pull.UpdatedAt,
            count.Open,
            count.AwaitingAgent);
    }

    /// <summary>
    /// lr wait の long-poll。指定したリポジトリで、Claude に未配信のイベントが来るまでレスポンスを返さない。
    /// 待っている間は利用中として数えるので、Claude が待機している間はサーバーが自動で終了しない。
    /// </summary>
    /// <param name="context">HttpContext。</param>
    /// <param name="repo">待ち受けるリポジトリの中のフォルダー。複数指定できる。</param>
    /// <param name="pulls">PR サービス。リポジトリの特定に使う。</param>
    /// <param name="service">スレッドサービス。</param>
    /// <param name="activity">アクティビティトラッカー。</param>
    /// <param name="lifetime">アプリケーションのライフタイム。</param>
    /// <returns>配信するイベント。別の lr wait が同じリポジトリを待ち受けていれば 409、サーバーが終了するなら 503。</returns>
    private static async Task<IResult> WaitAsync(
        HttpContext context, string[] repo, PullService pulls, ThreadService service, ActivityTracker activity, IHostApplicationLifetime lifetime) {
        if (repo.Length == 0) {
            throw new ReviewException("待ち受けるリポジトリを指定してください。");
        }
        var repositoryKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var directory in repo) {
            repositoryKeys.Add((await pulls.LocateAsync(directory, context.RequestAborted)).Key);
        }
        using var connection = activity.Connect();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        try {
            var events = await service.WaitForAgentAsync(repositoryKeys, linked.Token);
            return events is null
                ? Results.Json(new ErrorResponse("別の lr wait が同じリポジトリをすでに待ち受けています。"), ApiJsonContext.Default.ErrorResponse, statusCode: StatusCodes.Status409Conflict)
                : Results.Json(events, ApiJsonContext.Default.AgentEventsResponse);
        } catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested) {
            return Results.Json(new ErrorResponse("サーバーが終了しました。"), ApiJsonContext.Default.ErrorResponse, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>サーバーを終了させる。レスポンスを返してから終了処理に入る。</summary>
    /// <param name="lifetime">アプリケーションのライフタイム。</param>
    /// <returns>受け付けたことを表すレスポンス。</returns>
    private static IResult Shutdown(IHostApplicationLifetime lifetime) {
        _ = Task.Run(async () => {
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            lifetime.StopApplication();
        });
        return Results.Accepted();
    }

    /// <summary>
    /// UI へイベントを SSE で送り続ける。PR を指定すると、接続している間その PR の差分の変化を監視する。
    /// 接続している間は利用中として数えるので、UI を開いている間はサーバーが自動で終了しない。
    /// </summary>
    /// <param name="context">HttpContext。</param>
    /// <param name="pull">差分の変化を監視する PR の ID。PR 一覧の画面では指定しない。</param>
    /// <param name="hub">イベントハブ。</param>
    /// <param name="watches">PR の差分の監視。</param>
    /// <param name="activity">アクティビティトラッカー。</param>
    /// <param name="lifetime">アプリケーションのライフタイム。</param>
    /// <returns>接続が切れるまで完了しないタスク。</returns>
    private static async Task StreamEventsAsync(
        HttpContext context, string? pull, EventHub hub, PullWatchRegistry watches, ActivityTracker activity, IHostApplicationLifetime lifetime) {
        var response = context.Response;
        response.ContentType = "text/event-stream; charset=utf-8";
        response.Headers.CacheControl = "no-store";

        using var connection = activity.Connect();
        using var watch = string.IsNullOrEmpty(pull) ? null : watches.Acquire(pull);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var cancellationToken = linked.Token;
        var channel = hub.Subscribe();
        try {
            await response.WriteAsync("retry: 3000\n\n", cancellationToken);
            await response.Body.FlushAsync(cancellationToken);
            while (!cancellationToken.IsCancellationRequested) {
                using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                heartbeat.CancelAfter(HeartbeatInterval);
                string message;
                try {
                    var serverEvent = await channel.Reader.ReadAsync(heartbeat.Token);
                    message = $"event: {serverEvent.Name}\ndata: {serverEvent.Data}\n\n";
                } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
                    message = ": ping\n\n";
                }
                await response.WriteAsync(message, cancellationToken);
                await response.Body.FlushAsync(cancellationToken);
            }
        } catch (OperationCanceledException) {
            // UI が閉じられたか、サーバーが終了する。
        } finally {
            hub.Unsubscribe(channel);
        }
    }
}
