using System.Diagnostics;
using System.Text;
using LocalReview.Applications;

namespace LocalReview.Infrastructure.Git;

/// <summary>git コマンドの実行結果。</summary>
/// <param name="ExitCode">終了コード。</param>
/// <param name="Output">標準出力。</param>
/// <param name="Error">標準エラー出力。</param>
public sealed record GitResult(int ExitCode, string Output, string Error) {
    /// <summary>終了コードが 0 なら <see langword="true"/>。</summary>
    public bool Succeeded => ExitCode == 0;
}

/// <summary>git コマンドを実行する。</summary>
public static class GitProcess {
    /// <summary>
    /// すべての呼び出しに付ける設定。
    /// 日本語のパスをそのまま出し、長いパスを扱えるようにし、リポジトリの設定による外部プログラムの起動（fsmonitor）を止める。
    /// パスはパターンとして解釈させない（<c>--literal-pathspecs</c>）。<c>app/[id]/page.tsx</c> のような名前が、<c>app/i/page.tsx</c> などにも一致して差分が混ざるため。
    /// </summary>
    private static readonly string[] CommonOptions = [
        "--literal-pathspecs",
        "-c", "core.quotepath=false",
        "-c", "core.longpaths=true",
        "-c", "core.fsmonitor=false",
    ];

    /// <summary>標準出力の読み取りに使う文字コード。BOM は付けない。</summary>
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    /// <summary>git コマンドを実行する。</summary>
    /// <param name="workingDirectory">実行するフォルダー。<c>-C</c> で渡す。</param>
    /// <param name="arguments">git に渡す引数。</param>
    /// <param name="cancellationToken">キャンセルトークン。キャンセル時はプロセスを kill する。</param>
    /// <returns>実行結果。</returns>
    /// <exception cref="ReviewException">git を起動できないとき。</exception>
    public static Task<GitResult> RunAsync(string workingDirectory, IEnumerable<string> arguments, CancellationToken cancellationToken) {
        return RunAsync(workingDirectory, arguments, null, cancellationToken);
    }

    /// <summary>git コマンドを、標準入力に文字列を渡して実行する。</summary>
    /// <param name="workingDirectory">実行するフォルダー。<c>-C</c> で渡す。</param>
    /// <param name="arguments">git に渡す引数。</param>
    /// <param name="input">標準入力に渡す文字列。<see langword="null"/> なら何も渡さない。</param>
    /// <param name="cancellationToken">キャンセルトークン。キャンセル時はプロセスを kill する。</param>
    /// <returns>実行結果。</returns>
    /// <exception cref="ReviewException">git を起動できないとき。</exception>
    public static async Task<GitResult> RunAsync(string workingDirectory, IEnumerable<string> arguments, string? input, CancellationToken cancellationToken) {
        var startInfo = new ProcessStartInfo("git") {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            StandardInputEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(workingDirectory);
        foreach (var option in CommonOptions) {
            startInfo.ArgumentList.Add(option);
        }
        foreach (var argument in arguments) {
            startInfo.ArgumentList.Add(argument);
        }
        startInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["LC_ALL"] = "C";

        Process process;
        try {
            process = Process.Start(startInfo) ?? throw new ReviewException("git を起動できませんでした。");
        } catch (System.ComponentModel.Win32Exception) {
            throw new ReviewException("git が見つかりません。git をインストールし、PATH に追加してください。");
        }

        using (process) {
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            if (input is not null) {
                await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken);
            }
            process.StandardInput.Close();
            try {
                await process.WaitForExitAsync(cancellationToken);
            } catch (OperationCanceledException) {
                process.Kill(entireProcessTree: true);
                throw;
            }
            return new GitResult(process.ExitCode, await outputTask, await errorTask);
        }
    }
}
