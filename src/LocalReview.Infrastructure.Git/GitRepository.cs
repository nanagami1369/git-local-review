using System.Text;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Infrastructure.Git;

/// <summary>git コマンドでリポジトリと作業ツリーを探す。</summary>
public sealed class GitRepositoryLocator : IRepositoryLocator {
    /// <inheritdoc/>
    public async Task<RepositoryLocation?> LocateAsync(string directory, CancellationToken cancellationToken) {
        var pathsTask = GitProcess.RunAsync(
            directory, ["rev-parse", "--path-format=absolute", "--git-common-dir", "--show-toplevel"], cancellationToken);
        // コミットがまだないブランチでも名前を取れるよう、rev-parse ではなく symbolic-ref を使う。detached HEAD なら失敗する。
        var branchTask = GitProcess.RunAsync(directory, ["symbolic-ref", "--short", "-q", "HEAD"], cancellationToken);
        var paths = await pathsTask;
        var branch = await branchTask;
        var lines = paths.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!paths.Succeeded || lines.Length < 2) {
            return null;
        }
        var currentBranch = branch.Succeeded ? branch.Output.Trim() : "";
        return new RepositoryLocation(
            Path.GetFullPath(lines[0]),
            Path.GetFullPath(lines[1]),
            currentBranch.Length == 0 ? null : currentBranch);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<WorkTreeEntry>?> ListWorkTreesAsync(string commonDirectory, CancellationToken cancellationToken) {
        if (!Directory.Exists(commonDirectory)) {
            return null;
        }
        var result = await GitProcess.RunAsync(commonDirectory, ["worktree", "list", "--porcelain", "-z"], cancellationToken);
        return result.Succeeded ? GitOutputParser.ParseWorkTreeList(result.Output) : null;
    }
}

/// <summary>指定したフォルダーで git を実行する <see cref="GitRepository"/> を作る。</summary>
public sealed class GitRepositoryFactory : IGitRepositoryFactory {
    /// <inheritdoc/>
    public IGitRepository Open(string directory) {
        return new GitRepository(directory);
    }
}

/// <summary>git コマンドでリポジトリを操作する。</summary>
/// <param name="directory">git を実行するフォルダー。作業ツリーのルートか、リポジトリの共通フォルダー。</param>
public sealed class GitRepository(string directory) : IGitRepository {
    /// <summary>差分を取得するときに必ず付けるオプション。外部の差分プログラムと表示の加工を止め、名前の変更を検出する。</summary>
    private static readonly string[] DiffOptions = ["--no-color", "--no-ext-diff", "--no-textconv", "-M"];

    /// <summary>バイナリ判定のために先頭から読むバイト数。git と同じ値。</summary>
    private const int BinaryProbeLength = 8000;

    /// <summary>コミットの情報を取得するときの書式。SHA、短縮 SHA、件名、参照名を NUL で区切る。</summary>
    private const string CommitFormat = "--format=%H%x00%h%x00%s%x00%D";

    /// <summary>git を実行するフォルダー。</summary>
    private readonly string _directory = directory;

    /// <inheritdoc/>
    public async Task<string?> ResolveCommitAsync(string revision, CancellationToken cancellationToken) {
        if (revision.StartsWith('-')) {
            return null;
        }
        var result = await RunAsync(["rev-parse", "--verify", "--quiet", "--end-of-options", $"{revision}^{{commit}}"], cancellationToken);
        return result.Succeeded ? result.Output.Trim() : null;
    }

    /// <inheritdoc/>
    public async Task<string?> FindMergeBaseAsync(string left, string right, CancellationToken cancellationToken) {
        var result = await RunAsync(["merge-base", "--end-of-options", left, right], cancellationToken);
        return result.Succeeded ? result.Output.Trim() : null;
    }

    /// <inheritdoc/>
    public async Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken) {
        // 終了コード 0 は祖先、1 は祖先でない。それ以外（コミットがないなど）も祖先でないものとして扱う。
        var result = await RunAsync(["merge-base", "--is-ancestor", "--end-of-options", ancestor, descendant], cancellationToken);
        return result.Succeeded;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LineCommit>> ListLineAsync(string mergeBaseSha, string headSha, int limit, CancellationToken cancellationToken) {
        var output = await RunCheckedAsync(
            ["log", "--first-parent", CommitFormat, $"-n{limit}", $"{mergeBaseSha}..{headSha}", "--"],
            cancellationToken);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(ParseCommit).ToList();
    }

    /// <inheritdoc/>
    public async Task<LineCommit> GetCommitAsync(string sha, CancellationToken cancellationToken) {
        var output = await RunCheckedAsync(["show", "-s", CommitFormat, "--end-of-options", sha], cancellationToken);
        return ParseCommit(output.TrimEnd('\n'));
    }

    /// <summary><see cref="CommitFormat"/> で出力した1行をコミットの情報に変換する。</summary>
    /// <param name="line">1行分の出力。</param>
    /// <returns>コミットの情報。</returns>
    private static LineCommit ParseCommit(string line) {
        var fields = line.Split('\0');
        return new LineCommit(fields[0], fields[1], fields[2], CommitLabelParser.Parse(fields.Length > 3 ? fields[3] : ""));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<FileChange>> ListChangesAsync(string baseSha, string? headSha, CancellationToken cancellationToken) {
        var revisions = headSha is null ? new[] { baseSha } : [baseSha, headSha];
        var rawTask = RunCheckedAsync(["diff", .. DiffOptions, "--raw", "--no-abbrev", "-z", .. revisions, "--"], cancellationToken);
        var numStatTask = RunCheckedAsync(["diff", .. DiffOptions, "--numstat", "-z", .. revisions, "--"], cancellationToken);
        var untrackedTask = headSha is null
            ? RunCheckedAsync(["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken)
            : Task.FromResult("");
        var entries = GitOutputParser.ParseRaw(await rawTask);
        var numStat = GitOutputParser.ParseNumStat(await numStatTask);

        var changes = new List<FileChange>();
        foreach (var entry in entries) {
            numStat.TryGetValue(entry.Path, out var counts);
            var isBinary = counts.Additions is null && counts.Deletions is null && numStat.ContainsKey(entry.Path);
            var contentId = headSha is null ? FixedContentId(entry) : CommittedContentId(entry);
            changes.Add(new FileChange(entry.Path, entry.OldPath, entry.Kind, counts.Additions, counts.Deletions, isBinary, false, contentId));
        }

        if (headSha is null) {
            foreach (var path in GitOutputParser.ParsePathList(await untrackedTask)) {
                changes.Add(await CreateUntrackedChangeAsync(path, cancellationToken));
            }
            changes = await AttachWorkTreeContentIdsAsync(changes, cancellationToken);
        }
        changes.Sort((left, right) => string.CompareOrdinal(left.Path, right.Path));
        return changes;
    }

    /// <summary>コミット同士の比較で、new 側の内容の ID を算出する。</summary>
    /// <param name="entry">変更の項目。</param>
    /// <returns>内容の ID。</returns>
    private static string CommittedContentId(RawDiffEntry entry) {
        return FixedContentId(entry) ?? entry.NewSha;
    }

    /// <summary>ファイルの中身を読まずに決まる ID を算出する。削除と submodule が該当する。</summary>
    /// <param name="entry">変更の項目。</param>
    /// <returns>内容の ID。中身を読む必要があれば <see langword="null"/>。</returns>
    private static string? FixedContentId(RawDiffEntry entry) {
        if (entry.Kind == FileChangeKind.Deleted) {
            return $"deleted:{entry.OldSha}";
        }
        return entry.IsSubmodule ? $"commit:{entry.NewSha}" : null;
    }

    /// <summary>
    /// 作業ツリーのファイルについて、内容の ID を <c>git hash-object</c> で算出して付ける。
    /// ID がすでにあるもの（削除、submodule）はそのままにする。
    /// </summary>
    /// <param name="changes">変更の一覧。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ID を付けた変更の一覧。算出できなかったものは <see langword="null"/> のまま。</returns>
    private async Task<List<FileChange>> AttachWorkTreeContentIdsAsync(List<FileChange> changes, CancellationToken cancellationToken) {
        var targets = changes
            .Where(change => change.ContentId is null && change.Kind != FileChangeKind.Deleted && !change.Path.Contains('\n', StringComparison.Ordinal))
            .Select(change => change.Path)
            .ToList();
        if (targets.Count == 0) {
            return changes;
        }

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = await GitProcess.RunAsync(
            _directory, ["hash-object", "--stdin-paths"], string.Join('\n', targets) + "\n", cancellationToken);
        var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (result.Succeeded && lines.Length == targets.Count) {
            for (var i = 0; i < targets.Count; i++) {
                hashes[targets[i]] = lines[i].Trim();
            }
        } else {
            // 途中で消えたファイルなどがあると一括では失敗するので、1件ずつ算出して読めたものだけ使う。
            foreach (var path in targets) {
                var single = await RunAsync(["hash-object", "--", path], cancellationToken);
                if (single.Succeeded) {
                    hashes[path] = single.Output.Trim();
                }
            }
        }
        return changes
            .Select(change => change.ContentId is null && hashes.TryGetValue(change.Path, out var hash) ? change with { ContentId = hash } : change)
            .ToList();
    }

    /// <inheritdoc/>
    public async Task<FileDiff> GetFileDiffAsync(string baseSha, string? headSha, FileChange change, int contextLines, CancellationToken cancellationToken) {
        if (change.IsUntracked) {
            return await ReadUntrackedAsDiffAsync(change.Path, cancellationToken);
        }
        var revisions = headSha is null ? new[] { baseSha } : [baseSha, headSha];
        var paths = change.OldPath is null ? new[] { change.Path } : [change.OldPath, change.Path];
        var output = await RunCheckedAsync(["diff", .. DiffOptions, $"-U{contextLines}", .. revisions, "--", .. paths], cancellationToken);
        return GitOutputParser.ParseUnifiedDiff(output);
    }

    /// <summary>未追跡のファイルの変更情報を作る。</summary>
    /// <param name="path">作業ツリーのルートからの相対パス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>追加として扱う変更情報。</returns>
    private async Task<FileChange> CreateUntrackedChangeAsync(string path, CancellationToken cancellationToken) {
        var content = await TryReadWorkTreeFileAsync(path, cancellationToken);
        if (content is null || IsBinary(content)) {
            return new FileChange(path, null, FileChangeKind.Added, null, null, true, true);
        }
        var lineCount = SplitLines(Decode(content)).Count;
        return new FileChange(path, null, FileChangeKind.Added, lineCount, 0, false, true);
    }

    /// <summary>未追跡のファイルを、全行が追加された差分として読む。</summary>
    /// <param name="path">作業ツリーのルートからの相対パス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ファイルの差分。</returns>
    private async Task<FileDiff> ReadUntrackedAsDiffAsync(string path, CancellationToken cancellationToken) {
        var content = await TryReadWorkTreeFileAsync(path, cancellationToken);
        if (content is null || IsBinary(content)) {
            return FileDiff.Binary;
        }
        var lines = SplitLines(Decode(content))
            .Select((text, index) => new DiffLine(DiffLineKind.Added, null, index + 1, text))
            .ToList();
        return lines.Count == 0 ? FileDiff.Empty : new FileDiff(false, [new DiffHunk(0, 1, lines)]);
    }

    /// <summary>作業ツリー内のファイルを読む。パスが作業ツリーの外を指す場合は読まない。</summary>
    /// <param name="path">作業ツリーのルートからの相対パス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ファイルの内容。読めなければ <see langword="null"/>。</returns>
    private async Task<byte[]?> TryReadWorkTreeFileAsync(string path, CancellationToken cancellationToken) {
        var root = Path.GetFullPath(_directory);
        var fullPath = Path.GetFullPath(Path.Combine(root, path));
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)) {
            return null;
        }
        try {
            return await File.ReadAllBytesAsync(fullPath, cancellationToken);
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlySet<string>> FindIgnoredAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken) {
        if (paths.Count == 0) {
            return new HashSet<string>(StringComparer.Ordinal);
        }
        var input = string.Concat(paths.Select(path => $"{path}\0"));
        var result = await GitProcess.RunAsync(_directory, ["check-ignore", "--stdin", "-z"], input, cancellationToken);
        // 終了コード 1 は「除外されているパスがない」。それ以外の失敗（サブモジュール内のパスなど）は判定できない。
        if (result.ExitCode is not (0 or 1)) {
            throw new ReviewException($"git check-ignore の実行に失敗しました: {result.Error.Trim()}");
        }
        return result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>先頭部分に NUL を含むかでバイナリかを判定する。git と同じ判定方法。</summary>
    /// <param name="content">ファイルの内容。</param>
    /// <returns>バイナリなら <see langword="true"/>。</returns>
    private static bool IsBinary(byte[] content) {
        return content.AsSpan(0, Math.Min(content.Length, BinaryProbeLength)).Contains((byte)0);
    }

    /// <summary>UTF-8 としてデコードする。先頭の BOM は取り除く。</summary>
    /// <param name="content">ファイルの内容。</param>
    /// <returns>デコードした文字列。</returns>
    private static string Decode(byte[] content) {
        var text = Encoding.UTF8.GetString(content);
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
    }

    /// <summary>行に分割する。末尾の改行の後ろは行として数えない。</summary>
    /// <param name="text">分割する文字列。</param>
    /// <returns>改行文字を除いた行の一覧。</returns>
    private static List<string> SplitLines(string text) {
        if (text.Length == 0) {
            return [];
        }
        var lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        if (text.EndsWith('\n')) {
            lines.RemoveAt(lines.Count - 1);
        }
        return lines;
    }

    /// <summary>対象のフォルダーで git を実行する。</summary>
    /// <param name="arguments">git に渡す引数。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>実行結果。</returns>
    private Task<GitResult> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken) {
        return GitProcess.RunAsync(_directory, arguments, cancellationToken);
    }

    /// <summary>作業ツリーのルートで git を実行し、失敗したら例外にする。</summary>
    /// <param name="arguments">git に渡す引数。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>標準出力。</returns>
    /// <exception cref="ReviewException">git が失敗したとき。</exception>
    private async Task<string> RunCheckedAsync(IEnumerable<string> arguments, CancellationToken cancellationToken) {
        var result = await RunAsync(arguments, cancellationToken);
        if (!result.Succeeded) {
            throw new ReviewException($"git の実行に失敗しました: {result.Error.Trim()}");
        }
        return result.Output;
    }
}
