using Microsoft.Extensions.DependencyInjection;

namespace LocalReview.Applications;

/// <summary>アプリケーション層のサービス登録。</summary>
public static class ServiceCollectionExtensions {
    /// <summary>アプリケーション層のサービスを登録する。</summary>
    /// <param name="services">サービスコレクション。</param>
    /// <returns>サービスコレクション。</returns>
    public static IServiceCollection AddLocalReviewApplications(this IServiceCollection services) {
        services.AddSingleton<PullService>();
        services.AddSingleton<RangeService>();
        services.AddSingleton<DiffService>();
        services.AddSingleton<ReviewStatusService>();
        services.AddSingleton<AgentInbox>();
        services.AddSingleton<SettingsService>();
        return services;
    }
}
