using LocalReview.Applications;
using Microsoft.Extensions.DependencyInjection;

namespace LocalReview.Infrastructure.Git;

/// <summary>git 連携のサービス登録。</summary>
public static class ServiceCollectionExtensions {
    /// <summary>git 連携のサービスを登録する。<see cref="WorkTree"/> は呼び出し側で登録する。</summary>
    /// <param name="services">サービスコレクション。</param>
    /// <returns>サービスコレクション。</returns>
    public static IServiceCollection AddLocalReviewGit(this IServiceCollection services) {
        services.AddSingleton<IWorkTreeLocator, GitWorkTreeLocator>();
        services.AddSingleton<IGitRepository, GitRepository>();
        return services;
    }
}
