using System.Globalization;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using LocalReview.Applications;
using LocalReview.Cli.Server;

namespace LocalReview.Cli;

/// <summary>lr pr のコマンド。PR の起票、書き換え、取得。サーバーが起動していなければ起動する（ブラウザは開かない）。</summary>
public sealed class PullCommands {
    /// <summary>PR を起票する。オプション名は gh pr create に合わせている。</summary>
    /// <param name="baseBranch">--base, Base のブランチ。ローカルのブランチか、リモート追跡ブランチ（origin/main など）。</param>
    /// <param name="title">タイトル（1行）。</param>
    /// <param name="head">Head のブランチ。省略すると今のブランチ。</param>
    /// <param name="body">Description（Markdown）。</param>
    /// <param name="bodyFile">Description を読むファイル。- なら標準入力から読む。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。git リポジトリの外なら 2、同じ Head のアクティブな PR があれば 5。</returns>
    public async Task<int> Create(
        string baseBranch, string title, string? head = null, string? body = null, string? bodyFile = null, CancellationToken cancellationToken = default) {
        var repository = await CommandSupport.FindRepositoryAsync(cancellationToken);
        if (repository is null) {
            return ExitCodes.NoServer;
        }
        var (text, error) = await ReadBodyAsync(body, bodyFile, cancellationToken);
        if (error is not null) {
            return error.Value;
        }
        var instance = await CommandSupport.StartServerAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var reply = await client.CreatePullAsync(new CreatePullRequest(repository.WorkTreeRoot, baseBranch, head, title, text), cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        var created = JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPullCreated)!;
        Console.WriteLine($"起票しました（{created.Pull.Id}）: {LocalInstance.BuildPageUrl(instance, created.Pull.Id)}");
        Console.WriteLine(FormatBodyLength(created.Pull));
        if (created.ArchivedSameHead is { } archived) {
            Console.WriteLine($"アーカイブ済みの PR {archived} が同じ Head にあります。続きなら lr pr unarchive {archived} を使えます。");
        }
        return ExitCodes.Success;
    }

    /// <summary>PR のタイトル、Description、Base を書き換える。指定したものだけ変える。</summary>
    /// <param name="pullId">PR の ID（例: p-7）。</param>
    /// <param name="title">タイトル（1行）。</param>
    /// <param name="body">Description（Markdown）。</param>
    /// <param name="bodyFile">Description を読むファイル。- なら標準入力から読む。</param>
    /// <param name="baseBranch">--base, Base のブランチ。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。PR が存在しなければ 3、アーカイブ済みなら 6。</returns>
    public async Task<int> Edit(
        [Argument] string pullId,
        string? title = null,
        string? body = null,
        string? bodyFile = null,
        string? baseBranch = null,
        CancellationToken cancellationToken = default) {
        var (text, error) = await ReadBodyAsync(body, bodyFile, cancellationToken);
        if (error is not null) {
            return error.Value;
        }
        if (title is null && text is null && baseBranch is null) {
            await Console.Error.WriteLineAsync("書き換える項目を --title、--body（--body-file）、--base のどれかで指定してください。");
            return ExitCodes.Error;
        }
        var instance = await CommandSupport.StartServerAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var reply = await client.EditPullAsync(pullId, new EditPullRequest(title, text, baseBranch), cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        Console.WriteLine($"書き換えました（{pullId}）");
        Console.WriteLine(FormatBodyLength(JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPull)!));
        return ExitCodes.Success;
    }

    /// <summary>このリポジトリの PR を JSON で出力する。既定はアーカイブ済み以外（アクティブとリモート PR）。Description は含めない。</summary>
    /// <param name="archived">アーカイブ済みの PR だけを出す。</param>
    /// <param name="all">状態に関係なくすべての PR を出す。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。git リポジトリの外なら 2。</returns>
    public async Task<int> List(bool archived = false, bool all = false, CancellationToken cancellationToken = default) {
        var repository = await CommandSupport.FindRepositoryAsync(cancellationToken);
        if (repository is null) {
            return ExitCodes.NoServer;
        }
        var instance = await CommandSupport.StartServerAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var state = all ? "all" : archived ? "archived" : "open";
        var reply = await client.ListPullsAsync(repository.WorkTreeRoot, state, cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        Console.WriteLine(CliOutput.Serialize(JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPullsResponse)!));
        return ExitCodes.Success;
    }

    /// <summary>アーカイブ済みの PR をアクティブに戻す。</summary>
    /// <param name="pullId">PR の ID（例: p-7）。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。PR が存在しなければ 3、同じ Head のアーカイブ済みでない PR があれば 5。</returns>
    public async Task<int> Unarchive([Argument] string pullId, CancellationToken cancellationToken = default) {
        var instance = await CommandSupport.StartServerAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var reply = await client.UnarchivePullAsync(pullId, cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        var pull = JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPull)!;
        // リモート PR はアーカイブ済みではないので、サーバーは状態を変えずに返す。
        Console.WriteLine(string.Equals(pull.State, "remote", StringComparison.Ordinal)
            ? $"{pullId} はリモート PR です。アーカイブ済みではないので、状態は変えていません。"
            : $"アーカイブから戻しました（{pullId}）");
        return ExitCodes.Success;
    }

    /// <summary>PR の詳細を JSON で出力する。</summary>
    /// <param name="pullId">PR の ID（例: p-7）。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>終了コード。PR が存在しなければ 3。</returns>
    public async Task<int> Show([Argument] string pullId, CancellationToken cancellationToken = default) {
        var instance = await CommandSupport.StartServerAsync(cancellationToken);
        if (instance is null) {
            return ExitCodes.Error;
        }
        using var client = new InstanceClient(instance);
        var reply = await client.GetPullAsync(pullId, cancellationToken);
        if (!reply.IsSuccess) {
            return ExitCodes.ReportFailure(reply);
        }
        Console.WriteLine(CliOutput.Serialize(JsonSerializer.Deserialize(reply.Body, ApiJsonContext.Default.AgentPull)!));
        return ExitCodes.Success;
    }

    /// <summary>Description を --body か --body-file から読む。</summary>
    /// <param name="body">--body の値。</param>
    /// <param name="bodyFile">--body-file の値。- なら標準入力。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>Description（指定がなければ <see langword="null"/>）と、読めなかったときの終了コード。</returns>
    private static async Task<(string? Text, int? Error)> ReadBodyAsync(string? body, string? bodyFile, CancellationToken cancellationToken) {
        if (body is not null && bodyFile is not null) {
            await Console.Error.WriteLineAsync("--body と --body-file は同時に指定できません。");
            return (null, ExitCodes.Error);
        }
        if (bodyFile is null) {
            return (body, null);
        }
        if (bodyFile == "-") {
            var input = await StandardInput.ReadAsync(cancellationToken);
            if (input is null) {
                await Console.Error.WriteLineAsync("--body-file - を指定したときは、Description を標準入力で渡してください。");
                return (null, ExitCodes.Error);
            }
            return (input, null);
        }
        try {
            return (await File.ReadAllTextAsync(bodyFile, new UTF8Encoding(false), cancellationToken), null);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            await Console.Error.WriteLineAsync($"「{bodyFile}」を読めませんでした: {exception.Message}");
            return (null, ExitCodes.Error);
        }
    }

    /// <summary>Description の文字数を、lr コマンドの出力の1行にする。</summary>
    /// <param name="pull">保存した後の PR。</param>
    /// <returns>出力する行。</returns>
    private static string FormatBodyLength(AgentPull pull) {
        return $"Description: {pull.BodyLength.ToString("N0", CultureInfo.InvariantCulture)} 文字";
    }
}
