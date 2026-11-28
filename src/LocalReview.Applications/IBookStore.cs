using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>1つのファイルにまとめて保存する一覧（<see cref="PullBook"/>）のストア。</summary>
/// <typeparam name="TBook">一覧の型。</typeparam>
public interface IBookStore<TBook> {
    /// <summary>一覧を読み込む。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>一覧。</returns>
    Task<TBook> LoadAsync(CancellationToken cancellationToken);

    /// <summary>一覧を読み込み、更新して保存する。読み込みから保存までの間、ほかの更新は待たせる。</summary>
    /// <typeparam name="TResult">更新の結果の型。</typeparam>
    /// <param name="update">今の一覧から、保存する一覧と結果を作る処理。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>更新の結果。</returns>
    Task<TResult> UpdateAsync<TResult>(Func<TBook, (TBook Book, TResult Result)> update, CancellationToken cancellationToken);
}
