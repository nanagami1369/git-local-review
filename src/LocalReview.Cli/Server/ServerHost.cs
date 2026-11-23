using System.Net;
using System.Security.Cryptography;
using LocalReview.Applications;
using LocalReview.Infrastructure.Git;
using LocalReview.Infrastructure.IO;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;

namespace LocalReview.Cli.Server;

/// <summary>このサーバーの接続先の情報。起動後に確定する。</summary>
public sealed class ServerIdentity {
    /// <summary>リッスンしているポート番号。</summary>
    public int Port { get; private set; }

    /// <summary>リクエストに添える認証トークン。</summary>
    public string Token { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>受け付ける <c>Host</c> ヘッダーの値。</summary>
    public string ExpectedHost => $"127.0.0.1:{Port}";

    /// <summary>受け付ける <c>Origin</c> ヘッダーの値。</summary>
    public string ExpectedOrigin => $"http://{ExpectedHost}";

    /// <summary>リッスンを始めたポート番号を記録する。</summary>
    /// <param name="port">ポート番号。</param>
    public void SetPort(int port) {
        Port = port;
    }
}

/// <summary>サーバーを起動し、終了まで動かす。</summary>
public static class ServerHost {
    /// <summary>起動の失敗や、作業ツリーの監視の停止を記録するログファイル名。</summary>
    public const string LogFileName = "server.log";

    /// <summary>サーバーを起動し、終了するまで待つ。起動中の例外はログファイルに書く。</summary>
    /// <param name="root">作業ツリーのルート。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。他のサーバーがすでに起動していれば何もせず 0。</returns>
    public static async Task<int> RunAsync(string root, CancellationToken cancellationToken) {
        var workTree = new WorkTree(Path.GetFullPath(root));
        try {
            return await RunCoreAsync(workTree, cancellationToken);
        } catch (Exception exception) {
            var logPath = new InstanceDirectory(workTree).GetFilePath(LogFileName);
            await File.AppendAllTextAsync(logPath, $"[{DateTimeOffset.Now:O}] {exception}{Environment.NewLine}", CancellationToken.None);
            return 1;
        }
    }

    /// <summary>サーバーを起動し、終了するまで待つ。</summary>
    /// <param name="workTree">対象の作業ツリー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。他のサーバーがすでに起動していれば何もせず 0。</returns>
    private static async Task<int> RunCoreAsync(WorkTree workTree, CancellationToken cancellationToken) {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default));
        builder.Services
            .AddSingleton(workTree)
            .AddSingleton(TimeProvider.System)
            .AddSingleton<ServerIdentity>()
            .AddSingleton<ActivityTracker>()
            .AddSingleton<EventHub>()
            .AddSingleton<IReviewNotifier, ReviewNotifier>()
            .AddHostedService<IdleShutdownService>()
            .AddHostedService<WorkTreeWatchService>()
            .AddLocalReviewGit()
            .AddLocalReviewIO()
            .AddLocalReviewApplications();

        await using var app = builder.Build();
        var registry = app.Services.GetRequiredService<IInstanceRegistry>();
        using var serverLock = registry.TryAcquireServerLock();
        if (serverLock is null) {
            return 0;
        }

        app.UseMiddleware<AccessGuard>();
        app.UseMiddleware<ErrorResponder>();
        EmbeddedAssets.Map(app);
        ApiEndpoints.Map(app);

        await app.StartAsync(cancellationToken);
        var identity = app.Services.GetRequiredService<ServerIdentity>();
        identity.SetPort(GetListeningPort(app));
        registry.Write(new InstanceInfo(Environment.ProcessId, identity.Port, identity.Token, workTree.Root));
        try {
            await app.WaitForShutdownAsync(cancellationToken);
        } finally {
            if (registry.Read()?.ProcessId == Environment.ProcessId) {
                registry.Delete();
            }
        }
        return 0;
    }

    /// <summary>実際にリッスンしているポート番号を取得する。</summary>
    /// <param name="app">起動済みのアプリ。</param>
    /// <returns>ポート番号。</returns>
    private static int GetListeningPort(WebApplication app) {
        var addresses = app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses;
        return new Uri(addresses.Single()).Port;
    }
}
