namespace LocalReview.Models;

/// <summary>コミットに付いているラベル（ブランチ名やタグ名）。</summary>
/// <param name="Name">表示名。</param>
/// <param name="IsTag">タグなら <see langword="true"/>。</param>
public sealed record CommitLabel(string Name, bool IsTag);

/// <summary>Head のブランチのコミット列上にあるコミット。</summary>
/// <param name="Sha">コミット SHA。</param>
/// <param name="ShortSha">短縮した SHA。</param>
/// <param name="Subject">コミットメッセージの1行目。</param>
/// <param name="Labels">このコミットに付いているブランチ名やタグ名。</param>
public sealed record LineCommit(string Sha, string ShortSha, string Subject, IReadOnlyList<CommitLabel> Labels);

/// <summary>git の <c>%D</c>（参照名の一覧）をラベルに変換する。</summary>
public static class CommitLabelParser {
    /// <summary>
    /// <c>HEAD -&gt; main, tag: v1.0, origin/main</c> の形の文字列をラベルに変換する。
    /// <c>HEAD</c> そのものと、リモートの <c>HEAD</c> はラベルにしない。
    /// </summary>
    /// <param name="decorations">git の <c>%D</c> の出力。</param>
    /// <returns>ラベルの一覧。</returns>
    public static IReadOnlyList<CommitLabel> Parse(string decorations) {
        var labels = new List<CommitLabel>();
        foreach (var raw in decorations.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
            if (raw.StartsWith("tag: ", StringComparison.Ordinal)) {
                labels.Add(new CommitLabel(raw["tag: ".Length..], true));
                continue;
            }
            var name = raw.StartsWith("HEAD -> ", StringComparison.Ordinal) ? raw["HEAD -> ".Length..] : raw;
            if (name == "HEAD" || name.EndsWith("/HEAD", StringComparison.Ordinal)) {
                continue;
            }
            labels.Add(new CommitLabel(name, false));
        }
        return labels;
    }
}
