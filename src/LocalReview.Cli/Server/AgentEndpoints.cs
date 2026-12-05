using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Cli.Server;

/// <summary>Claude 向け（lr コマンド）の API（<c>/api/agent</c>）。ファイルのステータスを返すものは作らない。</summary>
public static class AgentEndpoints {
    /// <summary>Claude 向けのエンドポイントを登録する。</summary>
    /// <param name="app">登録先の WebApplication。</param>
    public static void Map(WebApplication app) {
        var agent = app.MapGroup("/api/agent");
        agent.MapGet("/status", GetStatusAsync);
        agent.MapPost("/pulls", CreatePullAsync);
        agent.MapPatch("/pulls/{id}", async (string id, EditPullRequest request, PullService pulls, CancellationToken cancellationToken) =>
            ToAgentPull(await pulls.EditAsync(id, request, cancellationToken), includeBody: true));
        agent.MapGet("/pulls", ListAgentPullsAsync);
        agent.MapPost("/pulls/{id}/unarchive", async (string id, PullService pulls, CancellationToken cancellationToken) =>
            ToAgentPull(await pulls.UnarchiveByAgentAsync(id, cancellationToken), includeBody: false));
        agent.MapGet("/pulls/{id}", async (string id, PullService pulls, CancellationToken cancellationToken) =>
            ToAgentPull(await pulls.GetAsync(id, cancellationToken), includeBody: true));
        agent.MapGet("/wait", WaitAsync);
        agent.MapPost("/shutdown", ServerEndpoints.Shutdown);
    }

    /// <summary>lr status 用に、サーバーの状態と、指定したフォルダーのリポジトリの PR の状況を返す。</summary>
    /// <param name="directory">lr コマンドのカレントフォルダー。省略したらリポジトリの情報を返さない。</param>
    /// <param name="inbox">Claude へのメッセージ配信。</param>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サーバーの状態。</returns>
    private static async Task<StatusResponse> GetStatusAsync(
        string? directory, AgentInbox inbox, PullService pulls, CancellationToken cancellationToken) {
        if (string.IsNullOrEmpty(directory)) {
            return new StatusResponse(Environment.ProcessId, inbox.WaitingPulls(), null, 0, 0);
        }
        var location = await pulls.LocateAsync(directory, cancellationToken);
        var repositoryPulls = (await pulls.ListAsync(cancellationToken))
            .Where(pull => string.Equals(pull.RepositoryKey, location.Key, StringComparison.Ordinal))
            .ToList();
        return new StatusResponse(
            Environment.ProcessId,
            [.. repositoryPulls.Where(pull => inbox.IsWaiting(pull.Id)).Select(pull => pull.Id)],
            location.WorkTreeRoot,
            repositoryPulls.Count(pull => pull.State == PullState.Active),
            repositoryPulls.Count(pull => pull.State == PullState.Remote));
    }

    /// <summary>lr pr create 用に PR を起票する。</summary>
    /// <param name="request">起票のリクエスト。</param>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>起票した PR。同じ Head のアーカイブ済みでない PR があれば 409 とその ID。</returns>
    private static async Task<IResult> CreatePullAsync(CreatePullRequest request, PullService pulls, CancellationToken cancellationToken) {
        var result = await pulls.CreateAsync(request, cancellationToken);
        if (result.Duplicate is { } duplicate) {
            return Results.Json(
                new ErrorResponse($"Head が「{duplicate.Head}」のアーカイブ済みでない PR {duplicate.Id} がすでにあります。書き換えるには lr pr edit {duplicate.Id} を使ってください。", duplicate.Id),
                ApiJsonContext.Default.ErrorResponse,
                statusCode: StatusCodes.Status409Conflict);
        }
        var created = new AgentPullCreated(ToAgentPull(result.Pull!, includeBody: true), result.ArchivedSameHead?.Id);
        return Results.Json(created, ApiJsonContext.Default.AgentPullCreated, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>lr pr list 用に、指定したフォルダーのリポジトリの PR を返す。</summary>
    /// <param name="directory">lr コマンドのカレントフォルダー。</param>
    /// <param name="state">絞り込む状態。<c>open</c>（既定。アーカイブ済み以外）、<c>archived</c>、<c>all</c>。</param>
    /// <param name="pulls">PR サービス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>PR の一覧。Description は省く。</returns>
    private static async Task<AgentPullsResponse> ListAgentPullsAsync(
        string directory, string? state, PullService pulls, CancellationToken cancellationToken) {
        var location = await pulls.LocateAsync(directory, cancellationToken);
        var filtered = (await pulls.ListAsync(cancellationToken))
            .Where(pull => string.Equals(pull.RepositoryKey, location.Key, StringComparison.Ordinal))
            .Where(pull => state switch {
                "all" => true,
                "archived" => pull.State == PullState.Archived,
                _ => pull.State.IsOpen(),
            })
            .Select(pull => ToAgentPull(pull, includeBody: false))
            .ToList();
        return new AgentPullsResponse(filtered);
    }

    /// <summary>PR を Claude 向けの形式にする。</summary>
    /// <param name="pull">PR。</param>
    /// <param name="includeBody">Description を含めるなら <see langword="true"/>。</param>
    /// <returns>Claude に渡す PR。</returns>
    private static AgentPull ToAgentPull(PullRequest pull, bool includeBody) {
        return new AgentPull(
            pull.Id,
            pull.Title,
            includeBody ? pull.Body : null,
            pull.Body.Length,
            pull.Base,
            pull.Head,
            ToStateName(pull.State),
            pull.WorkTreeRoot,
            pull.CreatedAt,
            pull.UpdatedAt);
    }

    /// <summary>PR の状態を Claude に渡す名前にする。</summary>
    /// <param name="state">PR の状態。</param>
    /// <returns><c>active</c>、<c>remote</c>、<c>archived</c> のどれか。</returns>
    private static string ToStateName(PullState state) {
        return state switch {
            PullState.Remote => "remote",
            PullState.Archived => "archived",
            _ => "active",
        };
    }

    /// <summary>Claude に渡すイベントの種類。変えた後の状態で決める。</summary>
    /// <param name="state">変えた後の状態。</param>
    /// <returns><c>pull.archived</c>、<c>pull.remote</c>、<c>pull.activated</c> のどれか。</returns>
    private static string ToEventType(PullState state) {
        return state switch {
            PullState.Remote => "pull.remote",
            PullState.Archived => "pull.archived",
            _ => "pull.activated",
        };
    }

    /// <summary>PR を Claude に渡す要約にする。</summary>
    /// <param name="pull">PR。</param>
    /// <returns>PR の要約。</returns>
    private static AgentPullReference ToReference(PullRequest pull) {
        return new AgentPullReference(pull.Id, pull.Title, pull.WorkTreeRoot);
    }

    /// <summary>
    /// lr wait の long-poll。指定した PR で、Claude に未配信のイベントが来るまでレスポンスを返さない。
    /// 待っている間は利用中として数えるので、Claude が待機している間はサーバーが自動で終了しない。
    /// </summary>
    /// <param name="context">HttpContext。</param>
    /// <param name="pull">待ち受ける PR の ID。複数指定できる。</param>
    /// <param name="pulls">PR サービス。PR があるかの確認に使う。</param>
    /// <param name="inbox">Claude へのイベント配信。</param>
    /// <param name="activity">アクティビティトラッカー。</param>
    /// <param name="lifetime">アプリケーションのライフタイム。</param>
    /// <returns>配信するイベント。PR がなければ 404、別の lr wait が同じ PR を待ち受けていれば 409、サーバーが終了するなら 503。</returns>
    private static async Task<IResult> WaitAsync(
        HttpContext context, string[] pull, PullService pulls, AgentInbox inbox, ActivityTracker activity, IHostApplicationLifetime lifetime) {
        if (pull.Length == 0) {
            throw new ReviewException("待ち受ける PR を指定してください。");
        }
        var pullIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pullId in pull) {
            pullIds.Add((await pulls.GetAsync(pullId.Trim(), context.RequestAborted)).Id);
        }
        using var connection = activity.Connect();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        try {
            var result = await inbox.WaitAsync(pullIds, linked.Token);
            if (result.IsBusy) {
                return Results.Json(new ErrorResponse("別の lr wait が同じ PR をすでに待ち受けています。"), ApiJsonContext.Default.ErrorResponse, statusCode: StatusCodes.Status409Conflict);
            }
            var events = result.PullEvents
                .Select(item => new AgentEventView(ToEventType(item.State), ToReference(item.Pull)))
                .ToList();
            return Results.Json(new AgentEventsResponse(events), ApiJsonContext.Default.AgentEventsResponse);
        } catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested) {
            return Results.Json(new ErrorResponse("サーバーが終了しました。"), ApiJsonContext.Default.ErrorResponse, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}

