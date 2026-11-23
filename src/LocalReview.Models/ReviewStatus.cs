namespace LocalReview.Models;

/// <summary>
/// ファイルごとのレビューの状態。ユーザーが自分の進み具合を把握するためのもので、Claude には渡さない。
/// </summary>
public enum ReviewStatus {
    /// <summary>未レビュー。内容が変わったときもこの状態に戻る。</summary>
    Unreviewed,

    /// <summary>レビュー済み。</summary>
    Reviewed,

    /// <summary>確認したが判断を保留した。</summary>
    Pending,

    /// <summary>問題があると判断した。</summary>
    Rejected,
}

/// <summary>ある内容のファイルに付けたステータス。</summary>
/// <param name="Path">ファイルのパス。</param>
/// <param name="ContentId">ステータスを付けたときの内容の ID。<see cref="FileChange.ContentId"/> と同じ値。</param>
/// <param name="Status">付けたステータス。<see cref="ReviewStatus.Unreviewed"/> は記録しない。</param>
/// <param name="UpdatedAt">付けた日時。</param>
public sealed record ReviewMark(string Path, string ContentId, ReviewStatus Status, DateTimeOffset UpdatedAt);

/// <summary>ステータスの記録の扱い。</summary>
public static class ReviewMarks {
    /// <summary>1つのパスについて残す記録の上限。古いものから消す。</summary>
    public const int MaxMarksPerPath = 20;

    /// <summary>
    /// ファイルの現在のステータスを算出する。パスと内容の両方が一致する記録があればそのステータス、なければ <see cref="ReviewStatus.Unreviewed"/>。
    /// 内容ごとに記録するので、内容が変われば自動で <see cref="ReviewStatus.Unreviewed"/> になり、範囲を切り替えて元の内容に戻ればステータスも戻る。
    /// </summary>
    /// <param name="marks">記録の一覧。</param>
    /// <param name="change">対象のファイル。</param>
    /// <returns>現在のステータス。</returns>
    public static ReviewStatus Find(IEnumerable<ReviewMark> marks, FileChange change) {
        if (change.ContentId is null) {
            return ReviewStatus.Unreviewed;
        }
        return marks.SingleOrDefault(mark =>
            string.Equals(mark.Path, change.Path, StringComparison.Ordinal)
            && string.Equals(mark.ContentId, change.ContentId, StringComparison.Ordinal))?.Status ?? ReviewStatus.Unreviewed;
    }

    /// <summary>記録を更新した一覧を返す。<see cref="ReviewStatus.Unreviewed"/> は記録を消すことで表す。</summary>
    /// <param name="marks">現在の記録。</param>
    /// <param name="mark">付けるステータス。</param>
    /// <returns>更新した記録の一覧。</returns>
    public static IReadOnlyList<ReviewMark> Apply(IEnumerable<ReviewMark> marks, ReviewMark mark) {
        var others = marks.Where(existing =>
            !(string.Equals(existing.Path, mark.Path, StringComparison.Ordinal)
              && string.Equals(existing.ContentId, mark.ContentId, StringComparison.Ordinal))).ToList();
        if (mark.Status != ReviewStatus.Unreviewed) {
            others.Add(mark);
        }
        var overflow = others
            .Where(existing => string.Equals(existing.Path, mark.Path, StringComparison.Ordinal))
            .OrderByDescending(existing => existing.UpdatedAt)
            .Skip(MaxMarksPerPath)
            .ToHashSet();
        return others.Where(existing => !overflow.Contains(existing)).ToList();
    }
}
