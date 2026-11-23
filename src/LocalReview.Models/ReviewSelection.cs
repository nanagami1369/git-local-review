namespace LocalReview.Models;

/// <summary>範囲の端点に選べるポイントの種類。</summary>
public enum RangePointKind {
    /// <summary>Base のブランチと分かれたポイント。範囲の始まりのデフォルト値。</summary>
    MergeBase,

    /// <summary>Compare のブランチのコミット列上にあるコミット。</summary>
    Commit,

    /// <summary>未コミットの変更を含む作業ツリーの状態。範囲の終わりのデフォルト値。</summary>
    WorkingTree,
}

/// <summary>範囲の端点のポイント。</summary>
/// <param name="Kind">ポイントの種類。</param>
/// <param name="Sha"><see cref="RangePointKind.Commit"/> のときのコミット SHA。それ以外は <see langword="null"/>。</param>
public sealed record RangePoint(RangePointKind Kind, string? Sha) {
    /// <summary>merge-base。</summary>
    public static RangePoint MergeBase { get; } = new(RangePointKind.MergeBase, null);

    /// <summary>作業ツリーの状態。</summary>
    public static RangePoint WorkingTree { get; } = new(RangePointKind.WorkingTree, null);

    /// <summary>コミットのポイントを作る。</summary>
    /// <param name="sha">コミット SHA。</param>
    /// <returns>作成したポイント。</returns>
    public static RangePoint Commit(string sha) {
        return new RangePoint(RangePointKind.Commit, sha);
    }
}

/// <summary>
/// 範囲セレクターの選択。Compare は常に現在のブランチで、ここには含めない。
/// 差分は Base のブランチとの merge-base から始まるコミット列上で、<see cref="From"/> から <see cref="To"/> までを取る。
/// </summary>
/// <param name="BaseBranch">Base のブランチ名。<see langword="null"/> ならデフォルトブランチ。</param>
/// <param name="From">範囲の始まり。</param>
/// <param name="To">範囲の終わり。</param>
public sealed record ReviewSelection(string? BaseBranch, RangePoint From, RangePoint To) {
    /// <summary>デフォルトの選択。デフォルトブランチとの merge-base から作業ツリーの状態まで。</summary>
    public static ReviewSelection Default { get; } = new(null, RangePoint.MergeBase, RangePoint.WorkingTree);

    /// <summary>端点の種類の組み合わせが有効か判定する。前後関係はコミット列を算出してから検証する。</summary>
    /// <returns>始まりに作業ツリーの状態、終わりに merge-base を選んでいなければ <see langword="true"/>。</returns>
    public bool HasValidKinds() {
        return From.Kind != RangePointKind.WorkingTree
            && To.Kind != RangePointKind.MergeBase
            && (From.Kind != RangePointKind.Commit || !string.IsNullOrEmpty(From.Sha))
            && (To.Kind != RangePointKind.Commit || !string.IsNullOrEmpty(To.Sha));
    }
}
