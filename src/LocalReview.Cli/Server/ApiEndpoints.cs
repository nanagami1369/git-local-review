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
        ui.MapGet("/session", async (WorkTree workTree, AgentInbox inbox, IReviewStateStore store, CancellationToken cancellationToken) =>
            new SessionResponse(workTree.Name, workTree.Root, inbox.IsWaiting, await store.LoadLastFileAsync(cancellationToken)));
        ui.MapGet("/base-candidates", (RangeService service, CancellationToken cancellationToken) => service.ListBaseCandidatesAsync(cancellationToken));
        ui.MapGet("/range", (RangeService service, CancellationToken cancellationToken) => service.GetCurrentAsync(cancellationToken));
        ui.MapPut("/range", (ReviewSelection selection, RangeService service, CancellationToken cancellationToken) => service.ChangeAsync(selection, cancellationToken));
        ui.MapPost("/range/reset", (RangeService service, CancellationToken cancellationToken) => service.ResetAsync(cancellationToken));
        ui.MapGet("/changes", (ReviewStatusService service, CancellationToken cancellationToken) => service.GetChangesAsync(cancellationToken));
        ui.MapPut("/status", (StatusRequest request, ReviewStatusService service, CancellationToken cancellationToken) => service.SetStatusAsync(request.Path, request.Status, cancellationToken));
        ui.MapGet("/file", (string path, ThreadService service, CancellationToken cancellationToken) => service.GetFileAsync(path, cancellationToken));
        ui.MapPost("/threads", (CreateThreadRequest request, ThreadService service, CancellationToken cancellationToken) =>
            service.CreateAsync(request.Path, request.Side, request.StartLine, request.EndLine, request.Body, cancellationToken));
        ui.MapPost("/threads/{id}/messages", (string id, MessageRequest request, ThreadService service, CancellationToken cancellationToken) =>
            service.AddHumanMessageAsync(id, request.Body, cancellationToken));
        ui.MapPost("/threads/{id}/resolve", (string id, ThreadService service, CancellationToken cancellationToken) => service.SetResolvedAsync(id, true, cancellationToken));
        ui.MapPost("/threads/{id}/reopen", (string id, ThreadService service, CancellationToken cancellationToken) => service.SetResolvedAsync(id, false, cancellationToken));
        ui.MapGet("/events", StreamEventsAsync);
        ui.MapPost("/shutdown", Shutdown);

        // Claude 向けエンドポイント。ファイルのステータスを返すものは作らない。
        var agent = app.MapGroup("/api/agent");
        agent.MapGet("/status", async (WorkTree workTree, AgentInbox inbox, ThreadService service, CancellationToken cancellationToken) =>
            new StatusResponse(workTree.Root, Environment.ProcessId, inbox.IsWaiting, await service.CountAwaitingAgentAsync(cancellationToken)));
        agent.MapGet("/threads", (bool? open, ThreadService service, CancellationToken cancellationToken) => service.ListForAgentAsync(open ?? false, cancellationToken));
        agent.MapGet("/wait", WaitAsync);
        agent.MapPost("/threads/{id}/reply", (string id, MessageRequest request, ThreadService service, CancellationToken cancellationToken) =>
            service.AddAgentReplyAsync(id, request.Body, cancellationToken));
        agent.MapPost("/shutdown", Shutdown);
    }

    /// <summary>
    /// lr wait の long-poll。Claude にユーザーの未配信メッセージが来るまでレスポンスを返さない。
    /// 待っている間は利用中として数えるので、Claude が待機している間はサーバーが自動で終了しない。
    /// </summary>
    /// <param name="context">HttpContext。</param>
    /// <param name="service">スレッドサービス。</param>
    /// <param name="activity">アクティビティトラッカー。</param>
    /// <param name="lifetime">アプリケーションのライフタイム。</param>
    /// <returns>配信するイベント。別の lr wait が待機中なら 409、サーバーが終了するなら 503。</returns>
    private static async Task<IResult> WaitAsync(HttpContext context, ThreadService service, ActivityTracker activity, IHostApplicationLifetime lifetime) {
        using var connection = activity.Connect();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        try {
            var events = await service.WaitForAgentAsync(linked.Token);
            return events is null
                ? Results.Json(new ErrorResponse("別の lr wait がすでに待機しています。"), ApiJsonContext.Default.ErrorResponse, statusCode: StatusCodes.Status409Conflict)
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
    /// UI へイベントを SSE で送り続ける。
    /// 接続している間は利用中として数えるので、UI を開いている間はサーバーが自動で終了しない。
    /// </summary>
    /// <param name="context">HttpContext。</param>
    /// <param name="hub">イベントハブ。</param>
    /// <param name="activity">アクティビティトラッカー。</param>
    /// <param name="lifetime">アプリケーションのライフタイム。</param>
    /// <returns>接続が切れるまで完了しないタスク。</returns>
    private static async Task StreamEventsAsync(HttpContext context, EventHub hub, ActivityTracker activity, IHostApplicationLifetime lifetime) {
        var response = context.Response;
        response.ContentType = "text/event-stream; charset=utf-8";
        response.Headers.CacheControl = "no-store";

        using var connection = activity.Connect();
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
