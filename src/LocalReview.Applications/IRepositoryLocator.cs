using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>フォルダーを含むリポジトリの場所。</summary>
/// <param name="CommonDirectory">リポジトリの共通フォルダー（<c>git rev-parse --git-common-dir</c>）の絶対パス。</param>
/// <param name="WorkTreeRoot">フォルダーを含む作業ツリーのルートの絶対パス。</param>
/// <param name="CurrentBranch">その作業ツリーでチェックアウトしているブランチ名。detached HEAD なら <see langword="null"/>。</param>
public sealed record RepositoryLocation(string CommonDirectory, string WorkTreeRoot, string? CurrentBranch) {
    /// <summary>リポジトリを識別するキー。</summary>
    public string Key { get; } = RepositoryKey.FromCommonDirectory(CommonDirectory);
}

/// <summary>リポジトリの作業ツリー。</summary>
/// <param name="Root">作業ツリーのルートの絶対パス。</param>
/// <param name="Branch">チェックアウトしているブランチ名（<c>refs/heads/</c> を除いたもの）。detached HEAD なら <see langword="null"/>。</param>
public sealed record WorkTreeEntry(string Root, string? Branch);

/// <summary>リポジトリと作業ツリーを探す。</summary>
public interface IRepositoryLocator {
    /// <summary>指定したフォルダーを含むリポジトリを探す。</summary>
    /// <param name="directory">探し始めるフォルダー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>リポジトリの場所。git リポジトリの外なら <see langword="null"/>。</returns>
    Task<RepositoryLocation?> LocateAsync(string directory, CancellationToken cancellationToken);

    /// <summary>リポジトリの作業ツリーを列挙する。</summary>
    /// <param name="commonDirectory">リポジトリの共通フォルダー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>作業ツリーの一覧。リポジトリが見つからなければ <see langword="null"/>。</returns>
    Task<IReadOnlyList<WorkTreeEntry>?> ListWorkTreesAsync(string commonDirectory, CancellationToken cancellationToken);
}

/// <summary><see cref="IRepositoryLocator"/> の共通の操作。</summary>
public static class RepositoryLocatorExtensions {
    /// <summary>ブランチをチェックアウトしている作業ツリーを探す。1つのブランチをチェックアウトできる作業ツリーは1つだけ。</summary>
    /// <param name="locator">リポジトリの探索。</param>
    /// <param name="commonDirectory">リポジトリの共通フォルダー。</param>
    /// <param name="branch">ブランチ名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>作業ツリーのルート。どこでもチェックアウトしていなければ <see langword="null"/>。</returns>
    /// <exception cref="ReviewException">リポジトリが見つからないとき。</exception>
    public static async Task<string?> FindCheckoutAsync(this IRepositoryLocator locator, string commonDirectory, string branch, CancellationToken cancellationToken) {
        var workTrees = await locator.ListWorkTreesAsync(commonDirectory, cancellationToken)
            ?? throw new ReviewException($"リポジトリが見つかりません（{commonDirectory}）。移動または削除された可能性があります。");
        return workTrees.SingleOrDefault(tree => string.Equals(tree.Branch, branch, StringComparison.Ordinal))?.Root;
    }
}
