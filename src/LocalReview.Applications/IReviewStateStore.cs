using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>PR ごとのレビューの状態（ファイルのステータス、最後に開いたファイル）を保存する。</summary>
public interface IReviewStateStore {
    /// <summary>PR のステータスの記録をすべて読み込む。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>記録の一覧。</returns>
    Task<IReadOnlyList<ReviewMark>> LoadMarksAsync(string pullId, CancellationToken cancellationToken);

    /// <summary>ステータスを記録する。同じパスと内容の記録があれば置き換える。<see cref="ReviewStatus.Unreviewed"/> は記録を消す。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="mark">記録するステータス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存の完了を表すタスク。</returns>
    Task SaveMarkAsync(string pullId, ReviewMark mark, CancellationToken cancellationToken);

    /// <summary>UI で最後に開いたファイルのパスを読み込む。サーバーの再起動後に同じファイルから再開するために使う。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ファイルのパス。記録がなければ <see langword="null"/>。</returns>
    Task<string?> LoadLastFileAsync(string pullId, CancellationToken cancellationToken);

    /// <summary>UI で最後に開いたファイルのパスを記録する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存の完了を表すタスク。</returns>
    Task SaveLastFileAsync(string pullId, string path, CancellationToken cancellationToken);
}
