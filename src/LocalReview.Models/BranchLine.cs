namespace LocalReview.Models;

/// <summary>コミットに付いているラベル（ブランチ名やタグ名）。</summary>
/// <param name="Name">表示名。</param>
/// <param name="IsTag">タグなら <see langword="true"/>。</param>
public sealed record CommitLabel(string Name, bool IsTag);

/// <summary>Compare のブランチのコミット列上にあるコミット。</summary>
/// <param name="Sha">コミット SHA。</param>
/// <param name="ShortSha">短縮した SHA。</param>
/// <param name="Subject">コミットメッセージの1行目。</param>
/// <param name="Labels">このコミットに付いているブランチ名やタグ名。</param>
public sealed record LineCommit(string Sha, string ShortSha, string Subject, IReadOnlyList<CommitLabel> Labels);

/// <summary>Base の候補になるブランチ。</summary>
/// <param name="Name">ブランチ名（<c>main</c>、<c>origin/main</c> など）。</param>
/// <param name="IsRemote">リモート追跡ブランチなら <see langword="true"/>。</param>
/// <param name="CommitsSinceFork">現在のブランチ側で、merge-base から今までに積まれたコミットの数。少ないほど近い。</param>
/// <param name="IsDefault">デフォルトブランチなら <see langword="true"/>。</param>
/// <param name="IsUpstream">現在のブランチの追跡先（push 先）なら <see langword="true"/>。</param>
/// <param name="IsCreationSource">reflog に現在のブランチの作成元として記録されていれば <see langword="true"/>。</param>
public sealed record BranchCandidate(
    string Name,
    bool IsRemote,
    int CommitsSinceFork,
    bool IsDefault,
    bool IsUpstream,
    bool IsCreationSource);

/// <summary>Base の候補の並べ方。</summary>
public static class BranchCandidateOrder {
    /// <summary>
    /// 近い順に並べる。追跡先は親ブランチではないので後ろに回し、
    /// merge-base が現在位置と同じ（積んだコミットが 0）ブランチは差分が出ないので最後に回す。
    /// </summary>
    /// <param name="candidates">並べる候補。</param>
    /// <returns>並べた候補。</returns>
    public static IReadOnlyList<BranchCandidate> Sort(IEnumerable<BranchCandidate> candidates) {
        return candidates
            .OrderBy(candidate => candidate.IsUpstream)
            .ThenBy(candidate => candidate.CommitsSinceFork == 0)
            .ThenBy(candidate => candidate.CommitsSinceFork)
            .ThenBy(candidate => candidate.IsRemote)
            .ThenBy(candidate => candidate.Name, StringComparer.Ordinal)
            .ToList();
    }
}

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
