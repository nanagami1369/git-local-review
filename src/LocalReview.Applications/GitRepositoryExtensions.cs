namespace LocalReview.Applications;

/// <summary>ブランチ名からコミットを解決する、<see cref="IGitRepository"/> の共通の操作。</summary>
public static class GitRepositoryExtensions {
    /// <summary>ローカルのブランチをコミットの SHA に解決する。</summary>
    /// <param name="git">git の操作。</param>
    /// <param name="branch">ブランチ名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの SHA。ブランチがなければ <see langword="null"/>。</returns>
    public static Task<string?> ResolveLocalBranchAsync(this IGitRepository git, string branch, CancellationToken cancellationToken) {
        return git.ResolveCommitAsync($"refs/heads/{branch}", cancellationToken);
    }

    /// <summary>Base のブランチをコミットの SHA に解決する。ローカルのブランチ、リモート追跡ブランチの順に探す。</summary>
    /// <param name="git">git の操作。</param>
    /// <param name="branch">ブランチ名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの SHA。ブランチがなければ <see langword="null"/>。</returns>
    public static async Task<string?> ResolveBaseBranchAsync(this IGitRepository git, string branch, CancellationToken cancellationToken) {
        return await git.ResolveCommitAsync($"refs/heads/{branch}", cancellationToken)
            ?? await git.ResolveCommitAsync($"refs/remotes/{branch}", cancellationToken);
    }
}
