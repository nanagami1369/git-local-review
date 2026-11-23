namespace LocalReview.Models;

/// <summary>範囲の端点に選べるポイントの種類。</summary>
public enum RangePointKind {
    /// <summary>Base のブランチと分かれたポイント（merge-base）。範囲の始まりのデフォルト値。</summary>
    MergeBase,

    /// <summary>Head のブランチのコミット列上にあるコミット。</summary>
    Commit,

    /// <summary>
    /// 最新の状態。Head がどこかの作業ツリーでチェックアウトされていれば未コミットの変更を含む作業ツリーの状態、なければ Head のコミット。
    /// 範囲の終わりのデフォルト値。
    /// </summary>
    Latest,
}

/// <summary>範囲の端点のポイント。</summary>
/// <param name="Kind">ポイントの種類。</param>
/// <param name="Sha"><see cref="RangePointKind.Commit"/> のときのコミット SHA。それ以外は <see langword="null"/>。</param>
public sealed record RangePoint(RangePointKind Kind, string? Sha) {
    /// <summary>merge-base。</summary>
    public static RangePoint MergeBase { get; } = new(RangePointKind.MergeBase, null);

    /// <summary>最新の状態。</summary>
    public static RangePoint Latest { get; } = new(RangePointKind.Latest, null);

    /// <summary>コミットのポイントを作る。</summary>
    /// <param name="sha">コミット SHA。</param>
    /// <returns>作成したポイント。</returns>
    public static RangePoint Commit(string sha) {
        return new RangePoint(RangePointKind.Commit, sha);
    }
}

/// <summary>
/// 範囲セレクターの選択。PR ごとに保存する。
/// 差分は PR の Base との merge-base から Head までのコミット列上で、<see cref="From"/> から <see cref="To"/> までを取る。
/// </summary>
/// <param name="From">範囲の始まり。</param>
/// <param name="To">範囲の終わり。</param>
public sealed record ReviewSelection(RangePoint From, RangePoint To) {
    /// <summary>デフォルトの選択。merge-base から最新まで。</summary>
    public static ReviewSelection Default { get; } = new(RangePoint.MergeBase, RangePoint.Latest);

    /// <summary>端点の種類の組み合わせが有効か判定する。前後関係はコミット列を算出してから検証する。</summary>
    /// <returns>始まりに最新、終わりに merge-base を選んでいなければ <see langword="true"/>。</returns>
    public bool HasValidKinds() {
        return From.Kind != RangePointKind.Latest
            && To.Kind != RangePointKind.MergeBase
            && (From.Kind != RangePointKind.Commit || !string.IsNullOrEmpty(From.Sha))
            && (To.Kind != RangePointKind.Commit || !string.IsNullOrEmpty(To.Sha));
    }
}
