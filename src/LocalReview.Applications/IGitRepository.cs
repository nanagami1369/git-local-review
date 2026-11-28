using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary><see cref="IGitRepository"/> を作る。</summary>
public interface IGitRepositoryFactory {
    /// <summary>指定したフォルダーで git を実行するリポジトリを作る。</summary>
    /// <param name="directory">
    /// git を実行するフォルダー。作業ツリーのルートなら作業中の変更も扱える。共通フォルダーならコミット同士の操作だけを扱える。
    /// </param>
    /// <returns>リポジトリ。</returns>
    IGitRepository Open(string directory);
}

/// <summary>1つのフォルダーで実行する git の操作。</summary>
public interface IGitRepository {
    /// <summary>リビジョン指定をコミットの SHA に解決する。</summary>
    /// <param name="revision">完全な参照名、コミット SHA など。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの SHA。解決できなければ <see langword="null"/>。</returns>
    Task<string?> ResolveCommitAsync(string revision, CancellationToken cancellationToken);

    /// <summary>2つのコミットの merge-base を算出する。</summary>
    /// <param name="left">1つ目のリビジョン。</param>
    /// <param name="right">2つ目のリビジョン。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>merge-base の SHA。共通の祖先がなければ <see langword="null"/>。</returns>
    Task<string?> FindMergeBaseAsync(string left, string right, CancellationToken cancellationToken);

    /// <summary>1つ目のコミットが2つ目のコミットの祖先（または同じコミット）か判定する。</summary>
    /// <param name="ancestor">祖先かどうかを調べるコミット SHA。</param>
    /// <param name="descendant">子孫の側のコミット SHA。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>祖先なら <see langword="true"/>。</returns>
    Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken);

    /// <summary>
    /// Head のコミットから merge-base まで、first-parent で辿ったコミット列を取得する。新しい順に並び、merge-base そのものは含めない。
    /// </summary>
    /// <param name="mergeBaseSha">merge-base のコミット SHA。</param>
    /// <param name="headSha">Head のコミット SHA。</param>
    /// <param name="limit">取得する最大件数。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの一覧。</returns>
    Task<IReadOnlyList<LineCommit>> ListLineAsync(string mergeBaseSha, string headSha, int limit, CancellationToken cancellationToken);

    /// <summary>1つのコミットの情報を取得する。</summary>
    /// <param name="sha">コミット SHA。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの情報。</returns>
    Task<LineCommit> GetCommitAsync(string sha, CancellationToken cancellationToken);

    /// <summary>範囲内で変更されたファイルの一覧を取得する。</summary>
    /// <param name="baseSha">base のコミット SHA。</param>
    /// <param name="headSha">head のコミット SHA。作業ツリーの状態なら <see langword="null"/>。このときは未追跡のファイルも含める。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>変更されたファイルの一覧。パスの順に並ぶ。</returns>
    Task<IReadOnlyList<FileChange>> ListChangesAsync(string baseSha, string? headSha, CancellationToken cancellationToken);

    /// <summary>1ファイルの差分を取得する。</summary>
    /// <param name="baseSha">base のコミット SHA。</param>
    /// <param name="headSha">head のコミット SHA。作業ツリーの状態なら <see langword="null"/>。</param>
    /// <param name="change">対象のファイル。<see cref="ListChangesAsync"/> が返したもの。</param>
    /// <param name="contextLines">変更箇所の前後に含める変更のない行の数。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ファイルの差分。</returns>
    Task<FileDiff> GetFileDiffAsync(string baseSha, string? headSha, FileChange change, int contextLines, CancellationToken cancellationToken);

    /// <summary>指定したパスのうち、.gitignore などで除外されているものを探す。追跡中のファイルは除外されていない扱いにする。</summary>
    /// <param name="paths">作業ツリーのルートからの相対パス。区切り文字は <c>/</c>。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>除外されているパス。</returns>
    /// <exception cref="ReviewException">判定できなかったとき。</exception>
    Task<IReadOnlySet<string>> FindIgnoredAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken);
}
