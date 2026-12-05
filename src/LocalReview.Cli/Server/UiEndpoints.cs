using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Cli.Server;

/// <summary>UI 向けの API（<c>/api/ui</c>）。</summary>
public static class UiEndpoints {
    /// <summary>SSE の接続を保つために空のコメントを送る間隔。</summary>
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(20);

    /// <summary>UI 向けのエンドポイントを登録する。</summary>
    /// <param name="app">登録先の WebApplication。</param>
    public static void Map(WebApplication app) {
        var ui = app.MapGroup("/api/ui");
        ui.MapGet("/session", (AgentInbox inbox) => new SessionResponse(inbox.WaitingRepositories()));
        ui.MapGet("/pulls", ListPullsAsync);
        ui.MapGet("/pulls/{id}", GetPullAsync);
        ui.MapPut("/pulls/{id}/state", (string id, PullStateRequest request, PullService pulls, CancellationToken cancellationToken) =>
            pulls.ChangeStateByHumanAsync(id, request.State, cancellationToken));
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
        ui.MapGet("/pulls/{id}/file", (string id, string path, ReviewStatusService service, CancellationToken cancellationToken) =>
            service.GetFileAsync(id, path, cancellationToken));
        ui.MapGet("/settings", (SettingsService settings, CancellationToken cancellationToken) =>
            settings.GetAsync(cancellationToken));
        ui.MapPut("/settings", (AppSettings request, SettingsService settings, CancellationToken cancellationToken) =>
            settings.SaveAsync(request, cancellationToken));
        ui.MapGet("/events", StreamEventsAsync);
        ui.MapPost("/shutdown", ServerEndpoints.Shutdown);
    }

    /// <summary>UI の PR 一覧を返す。状態に関係なくすべて返し、UI がタブで分ける。</summary>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR 一覧。</returns>
    private static async Task<PullListResponse> ListPullsAsync(PullService pulls, CancellationToken cancellationToken) {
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
            pull.UpdatedAt)).ToList();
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
