using System.Globalization;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Infrastructure.Git;

/// <summary>git の出力を解析する。</summary>
public static class GitOutputParser {
    /// <summary>
    /// <c>git diff --raw -z --no-abbrev</c> の出力を解析する。
    /// 各項目は「<c>:旧モード 新モード 旧 SHA 新 SHA 状態</c>」の後に、パス（名前の変更とコピーは旧パスと新パス）が NUL 区切りで続く。
    /// </summary>
    /// <param name="output">git の出力。</param>
    /// <returns>変更の一覧。</returns>
    /// <exception cref="FormatException">形式が正しくないとき。</exception>
    public static IReadOnlyList<RawDiffEntry> ParseRaw(string output) {
        var fields = output.Split('\0');
        var results = new List<RawDiffEntry>();
        var index = 0;
        while (index < fields.Length && fields[index].Length > 0) {
            var header = fields[index].TrimStart(':').Split(' ');
            if (header.Length < 5) {
                throw new FormatException($"git diff --raw の出力を解析できません: {fields[index]}");
            }
            var (newMode, oldSha, newSha, status) = (header[1], header[2], header[3], header[4]);
            var kind = status[0] switch {
                'A' => FileChangeKind.Added,
                'D' => FileChangeKind.Deleted,
                'R' => FileChangeKind.Renamed,
                'C' => FileChangeKind.Copied,
                'T' => FileChangeKind.TypeChanged,
                _ => FileChangeKind.Modified,
            };
            if (kind is FileChangeKind.Renamed or FileChangeKind.Copied) {
                results.Add(new RawDiffEntry(fields[index + 2], fields[index + 1], kind, oldSha, newSha, newMode));
                index += 3;
            } else {
                results.Add(new RawDiffEntry(fields[index + 1], null, kind, oldSha, newSha, newMode));
                index += 2;
            }
        }
        return results;
    }

    /// <summary>
    /// <c>git diff --numstat -z</c> の出力を解析する。
    /// 通常は「追加数 TAB 削除数 TAB パス」、名前の変更とコピーは「追加数 TAB 削除数 TAB」の後に旧パスと新パスが NUL 区切りで続く。
    /// バイナリファイルの行数は <c>-</c> になる。
    /// </summary>
    /// <param name="output">git の出力。</param>
    /// <returns>new 側のパスをキーにした追加数と削除数。バイナリは両方 <see langword="null"/>。</returns>
    public static IReadOnlyDictionary<string, (int? Additions, int? Deletions)> ParseNumStat(string output) {
        var fields = output.Split('\0');
        var results = new Dictionary<string, (int?, int?)>(StringComparer.Ordinal);
        var index = 0;
        while (index < fields.Length && fields[index].Length > 0) {
            var parts = fields[index].Split('\t');
            var additions = ParseCount(parts[0]);
            var deletions = ParseCount(parts[1]);
            string path;
            if (parts[2].Length == 0) {
                path = fields[index + 2];
                index += 3;
            } else {
                path = parts[2];
                index += 1;
            }
            results[path] = (additions, deletions);
        }
        return results;
    }

    /// <summary>NUL 区切りのパス一覧（<c>git ls-files -z</c> などの出力）を解析する。</summary>
    /// <param name="output">git の出力。</param>
    /// <returns>パスの一覧。</returns>
    public static IReadOnlyList<string> ParsePathList(string output) {
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// <c>git worktree list --porcelain -z</c> の出力を解析する。
    /// 作業ツリーごとに <c>worktree &lt;パス&gt;</c>、<c>HEAD &lt;SHA&gt;</c>、<c>branch &lt;参照名&gt;</c>（または <c>detached</c>）などの項目が NUL で区切られ、
    /// 作業ツリーの間は空の項目で区切られる。bare リポジトリの項目は作業ツリーではないので除く。
    /// </summary>
    /// <param name="output">git の出力。</param>
    /// <returns>作業ツリーの一覧。パスは区切り文字を OS の形式にそろえた絶対パス。</returns>
    public static IReadOnlyList<WorkTreeEntry> ParseWorkTreeList(string output) {
        const string WorkTreePrefix = "worktree ";
        const string BranchPrefix = "branch refs/heads/";
        var entries = new List<WorkTreeEntry>();
        string? root = null;
        string? branch = null;
        var isBare = false;
        foreach (var field in output.Split('\0')) {
            if (field.Length == 0) {
                if (root is not null && !isBare) {
                    entries.Add(new WorkTreeEntry(Path.GetFullPath(root), branch));
                }
                (root, branch, isBare) = (null, null, false);
            } else if (field.StartsWith(WorkTreePrefix, StringComparison.Ordinal)) {
                root = field[WorkTreePrefix.Length..];
            } else if (field.StartsWith(BranchPrefix, StringComparison.Ordinal)) {
                branch = field[BranchPrefix.Length..];
            } else if (field == "bare") {
                isBare = true;
            }
        }
        return entries;
    }

    /// <summary>
    /// 1ファイル分の <c>git diff</c> の出力（ユニファイド形式）を解析する。
    /// ハンクヘッダー（<c>@@ -a,b +c,d @@</c>）より前のヘッダーはスキップし、バイナリの表記があればバイナリとして返す。
    /// </summary>
    /// <param name="output">git の出力。</param>
    /// <returns>ファイルの差分。</returns>
    public static FileDiff ParseUnifiedDiff(string output) {
        var hunks = new List<DiffHunk>();
        List<DiffLine>? lines = null;
        var oldStart = 0;
        var newStart = 0;
        var oldNumber = 0;
        var newNumber = 0;

        foreach (var rawLine in output.Split('\n')) {
            var line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
            if (line.StartsWith("@@", StringComparison.Ordinal)) {
                if (lines is not null) {
                    hunks.Add(new DiffHunk(oldStart, newStart, lines));
                }
                (oldStart, newStart) = ParseHunkHeader(line);
                oldNumber = oldStart;
                newNumber = newStart;
                lines = [];
                continue;
            }
            if (lines is null) {
                if (line.StartsWith("Binary files ", StringComparison.Ordinal) || line.StartsWith("GIT binary patch", StringComparison.Ordinal)) {
                    return FileDiff.Binary;
                }
                continue;
            }
            if (line.Length == 0) {
                continue;
            }
            switch (line[0]) {
                case ' ':
                    lines.Add(new DiffLine(DiffLineKind.Context, oldNumber++, newNumber++, line[1..]));
                    break;
                case '-':
                    lines.Add(new DiffLine(DiffLineKind.Deleted, oldNumber++, null, line[1..]));
                    break;
                case '+':
                    lines.Add(new DiffLine(DiffLineKind.Added, null, newNumber++, line[1..]));
                    break;
                default:
                    // 「\ No newline at end of file」などの注記は表示しない。
                    break;
            }
        }
        if (lines is not null) {
            hunks.Add(new DiffHunk(oldStart, newStart, lines));
        }
        return new FileDiff(false, hunks);
    }

    /// <summary>ハンクヘッダー <c>@@ -a[,b] +c[,d] @@</c> から開始行番号を取り出す。</summary>
    /// <param name="header">ハンクヘッダーの行。</param>
    /// <returns>old 側と new 側の開始行番号。</returns>
    /// <exception cref="FormatException">ヘッダーの形式が正しくないとき。</exception>
    private static (int OldStart, int NewStart) ParseHunkHeader(string header) {
        var parts = header.Split(' ');
        if (parts.Length < 3 || !parts[1].StartsWith('-') || !parts[2].StartsWith('+')) {
            throw new FormatException($"ハンクの見出しを解析できません: {header}");
        }
        return (ParseStart(parts[1][1..]), ParseStart(parts[2][1..]));
    }

    /// <summary>ハンクの範囲 <c>a[,b]</c> から開始行番号を取り出す。</summary>
    /// <param name="range">範囲の文字列。</param>
    /// <returns>開始行番号。</returns>
    private static int ParseStart(string range) {
        var comma = range.IndexOf(',', StringComparison.Ordinal);
        var start = comma < 0 ? range : range[..comma];
        return int.Parse(start, CultureInfo.InvariantCulture);
    }

    /// <summary>numstat の行数を解析する。</summary>
    /// <param name="value">行数の文字列。バイナリは <c>-</c>。</param>
    /// <returns>行数。バイナリは <see langword="null"/>。</returns>
    private static int? ParseCount(string value) {
        return value == "-" ? null : int.Parse(value, CultureInfo.InvariantCulture);
    }
}

/// <summary><c>git diff --raw</c> の1項目。</summary>
/// <param name="Path">new 側のパス。</param>
/// <param name="OldPath">old 側のパス。名前の変更とコピーのときだけ値を持つ。</param>
/// <param name="Kind">変更の種類。</param>
/// <param name="OldSha">old 側の blob の SHA。存在しなければ 0 が並ぶ。</param>
/// <param name="NewSha">new 側の blob の SHA。作業ツリーとの比較で git がまだ計算していなければ 0 が並ぶ。</param>
/// <param name="NewMode">new 側のファイルモード。submodule は <c>160000</c>。</param>
public sealed record RawDiffEntry(string Path, string? OldPath, FileChangeKind Kind, string OldSha, string NewSha, string NewMode) {
    /// <summary>submodule のモード。</summary>
    public const string SubmoduleMode = "160000";

    /// <summary>new 側が submodule なら <see langword="true"/>。</summary>
    public bool IsSubmodule => NewMode == SubmoduleMode;
}
