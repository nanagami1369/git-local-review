using LocalReview.Applications;
using LocalReview.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LocalReview.Infrastructure.IO;

/// <summary>ファイル入出力のサービス登録。</summary>
public static class ServiceCollectionExtensions {
    /// <summary>ファイル入出力のサービスを登録する。</summary>
    /// <param name="services">サービスコレクション。</param>
    /// <returns>サービスコレクション。</returns>
    public static IServiceCollection AddLocalReviewIO(this IServiceCollection services) {
        services.AddSingleton<AppDirectory>();
        services.AddSingleton<IInstanceRegistry, InstanceRegistry>();
        services.AddSingleton<IReviewStateStore, ReviewStateFileStore>();
        services.AddSingleton<IBookStore<PullBook>, PullFileStore>();
        services.AddSingleton<IBookStore<AppSettings>, SettingsFileStore>();
        services.AddSingleton<IDirectoryWatcher, DirectoryWatcher>();
        return services;
    }
}
