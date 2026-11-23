using LocalReview.Applications;
using Microsoft.Extensions.DependencyInjection;

namespace LocalReview.Infrastructure.IO;

/// <summary>ファイル入出力のサービス登録。</summary>
public static class ServiceCollectionExtensions {
    /// <summary>ファイル入出力のサービスを登録する。<see cref="WorkTree"/> は呼び出し側で登録する。</summary>
    /// <param name="services">サービスコレクション。</param>
    /// <returns>サービスコレクション。</returns>
    public static IServiceCollection AddLocalReviewIO(this IServiceCollection services) {
        services.AddSingleton<InstanceDirectory>();
        services.AddSingleton<IInstanceRegistry, InstanceRegistry>();
        services.AddSingleton<IReviewStateStore, ReviewStateFileStore>();
        services.AddSingleton<IThreadStore, ThreadFileStore>();
        services.AddSingleton<IWorkTreeWatcher, WorkTreeWatcher>();
        return services;
    }
}
