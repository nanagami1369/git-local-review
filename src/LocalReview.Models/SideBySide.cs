namespace LocalReview.Models;

/// <summary>サイドバイサイドの差分表示の片側の1行。</summary>
/// <param name="Number">行番号。</param>
/// <param name="Text">行の内容。</param>
/// <param name="Kind">行の種類。</param>
/// <param name="Changes">
/// 行の中で変わった範囲。対にした削除行と追加行を比べられたときだけ持つ。
/// それ以外は <see langword="null"/>（行全体が変わったものとして扱う）。
/// </param>
public sealed record SideBySideCell(int Number, string Text, DiffLineKind Kind, IReadOnlyList<TextSpan>? Changes = null);

/// <summary>サイドバイサイドの差分表示の1行。</summary>
/// <param name="Left">old 側の行。old 側に対応する行がなければ <see langword="null"/>。</param>
/// <param name="Right">new 側の行。new 側に対応する行がなければ <see langword="null"/>。</param>
/// <param name="IsGap">ハンクとハンクの間で省略された行の位置を表すなら <see langword="true"/>。このとき左右とも <see langword="null"/>。</param>
public sealed record SideBySideRow(SideBySideCell? Left, SideBySideCell? Right, bool IsGap) {
    /// <summary>省略位置を表す行。</summary>
    public static SideBySideRow Gap { get; } = new(null, null, true);
}

/// <summary>差分をサイドバイサイドの行へ変換する。</summary>
public static class SideBySideBuilder {
    /// <summary>
    /// ハンクをサイドバイサイドの行の一覧に変換する。
    /// 連続する削除行と追加行は、似ている行どうしを対にして同じ行に置く。対にならなかった行は上から順に並べ、数が合わない分は反対側を空欄にする。
    /// </summary>
    /// <param name="diff">変換する差分。</param>
    /// <returns>サイドバイサイドの行の一覧。ハンクの前後や間で省略された箇所には <see cref="SideBySideRow.Gap"/> を置く。</returns>
    public static IReadOnlyList<SideBySideRow> Build(FileDiff diff) {
        var rows = new List<SideBySideRow>();
        var deleted = new List<DiffLine>();
        var added = new List<DiffLine>();

        for (var hunkIndex = 0; hunkIndex < diff.Hunks.Count; hunkIndex++) {
            var hunk = diff.Hunks[hunkIndex];
            var startsAtTop = hunk.OldStart <= 1 && hunk.NewStart <= 1;
            if (hunkIndex > 0 || !startsAtTop) {
                rows.Add(SideBySideRow.Gap);
            }
            foreach (var line in hunk.Lines) {
                switch (line.Kind) {
                    case DiffLineKind.Deleted:
                        if (added.Count > 0) {
                            FlushChanges(rows, deleted, added);
                        }
                        deleted.Add(line);
                        break;
                    case DiffLineKind.Added:
                        added.Add(line);
                        break;
                    default:
                        FlushChanges(rows, deleted, added);
                        rows.Add(new SideBySideRow(
                            new SideBySideCell(line.OldNumber!.Value, line.Text, DiffLineKind.Context),
                            new SideBySideCell(line.NewNumber!.Value, line.Text, DiffLineKind.Context),
                            false));
                        break;
                }
            }
            FlushChanges(rows, deleted, added);
        }
        return rows;
    }

    /// <summary>
    /// バッファした削除行と追加行を対にして行一覧へ書き出し、バッファをクリアする。
    /// 似ている行どうしを、順番を崩さずに対にする（<see cref="ChangeBlockAligner"/>）。行を足したり消したりして行の数がずれても、一か所だけ変えた行が正しく対になるようにするため。
    /// 対にならなかった行は、対と対の間で上から順に並べ、数が合わない分は反対側を空欄にする。
    /// 比べる手間が上限を超えるまったく別物のブロックは、すべて上から順に並べる。
    /// </summary>
    /// <param name="rows">書き出し先の行一覧。</param>
    /// <param name="deleted">バッファした削除行。</param>
    /// <param name="added">バッファした追加行。</param>
    private static void FlushChanges(List<SideBySideRow> rows, List<DiffLine> deleted, List<DiffLine> added) {
        var pairs = deleted.Count > 0 && added.Count > 0
            ? ChangeBlockAligner.Align([.. deleted.Select(line => line.Text)], [.. added.Select(line => line.Text)]) ?? []
            : [];
        var (deletedPosition, addedPosition) = (0, 0);
        foreach (var pair in pairs) {
            AddInOrder(rows, deleted, deletedPosition, pair.OldIndex, added, addedPosition, pair.NewIndex);
            rows.Add(new SideBySideRow(
                new SideBySideCell(deleted[pair.OldIndex].OldNumber!.Value, deleted[pair.OldIndex].Text, DiffLineKind.Deleted, pair.Changes.Old),
                new SideBySideCell(added[pair.NewIndex].NewNumber!.Value, added[pair.NewIndex].Text, DiffLineKind.Added, pair.Changes.New),
                false));
            (deletedPosition, addedPosition) = (pair.OldIndex + 1, pair.NewIndex + 1);
        }
        AddInOrder(rows, deleted, deletedPosition, deleted.Count, added, addedPosition, added.Count);
        deleted.Clear();
        added.Clear();
    }

    /// <summary>
    /// 対にならなかった削除行と追加行の範囲を、上から順に並べて行一覧へ書き出す。数が合わない分は反対側を空欄にする。
    /// ここで並ぶ行どうしは似ていないことが多いが、比べられれば行の中で変わった範囲を付ける（手間が上限を超えて対を選ばなかったとき）。
    /// </summary>
    /// <param name="rows">書き出し先の行一覧。</param>
    /// <param name="deleted">削除行。</param>
    /// <param name="deletedStart">書き出す削除行の始まりの位置。</param>
    /// <param name="deletedEnd">書き出す削除行の終わりの位置（含まない）。</param>
    /// <param name="added">追加行。</param>
    /// <param name="addedStart">書き出す追加行の始まりの位置。</param>
    /// <param name="addedEnd">書き出す追加行の終わりの位置（含まない）。</param>
    private static void AddInOrder(
        List<SideBySideRow> rows, List<DiffLine> deleted, int deletedStart, int deletedEnd, List<DiffLine> added, int addedStart, int addedEnd) {
        var count = Math.Max(deletedEnd - deletedStart, addedEnd - addedStart);
        for (var i = 0; i < count; i++) {
            var left = deletedStart + i < deletedEnd
                ? new SideBySideCell(deleted[deletedStart + i].OldNumber!.Value, deleted[deletedStart + i].Text, DiffLineKind.Deleted)
                : null;
            var right = addedStart + i < addedEnd
                ? new SideBySideCell(added[addedStart + i].NewNumber!.Value, added[addedStart + i].Text, DiffLineKind.Added)
                : null;
            if (left is not null && right is not null && InlineDiff.Compute(left.Text, right.Text) is { } changes) {
                left = left with { Changes = changes.Old };
                right = right with { Changes = changes.New };
            }
            rows.Add(new SideBySideRow(left, right, false));
        }
    }
}
