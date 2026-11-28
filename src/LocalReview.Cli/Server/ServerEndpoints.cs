namespace LocalReview.Cli.Server;

/// <summary>API のエンドポイントの登録と、UI 向けと Claude 向けで共通のエンドポイント。</summary>
public static class ServerEndpoints {
    /// <summary>API のエンドポイントを登録する。</summary>
    /// <param name="app">登録先の WebApplication。</param>
    public static void Map(WebApplication app) {
        UiEndpoints.Map(app);
        AgentEndpoints.Map(app);
    }

    /// <summary>サーバーを終了させる。レスポンスを返してから終了処理に入る。</summary>
    /// <param name="lifetime">アプリケーションのライフタイム。</param>
    /// <returns>受け付けたことを表すレスポンス。</returns>
    public static IResult Shutdown(IHostApplicationLifetime lifetime) {
        _ = Task.Run(async () => {
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            lifetime.StopApplication();
        });
        return Results.Accepted();
    }
}
