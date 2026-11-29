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
    /// 連続する削除行と追加行は上から順に対にして同じ行に置き、数が合わない分は反対側を空欄にする。
    /// </summary>
    /// <param name="diff">変換する差分。</param>
    /// <param name="contextLines">
    /// 差分を取得したときに指定した前後の行数。最後のハンクの後ろの変更のない行がこの行数ちょうどあれば、ファイルの続きを省略しているとみなし、末尾にも省略位置を置く。
    /// git はファイルの終わりに届くとこの行数より少なくするため。<see langword="null"/> なら末尾には置かない。
    /// </param>
    /// <returns>サイドバイサイドの行の一覧。ハンクの前後や間で省略された箇所には <see cref="SideBySideRow.Gap"/> を置く。</returns>
    public static IReadOnlyList<SideBySideRow> Build(FileDiff diff, int? contextLines = null) {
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
        if (contextLines is { } count && diff.Hunks.Count > 0 && CountTrailingContext(diff.Hunks[^1]) >= count) {
            rows.Add(SideBySideRow.Gap);
        }
        return rows;
    }

    /// <summary>ハンクの末尾に続く、変更のない行の数を数える。</summary>
    /// <param name="hunk">数えるハンク。</param>
    /// <returns>末尾の変更のない行の数。</returns>
    private static int CountTrailingContext(DiffHunk hunk) {
        var count = 0;
        for (var i = hunk.Lines.Count - 1; i >= 0 && hunk.Lines[i].Kind == DiffLineKind.Context; i--) {
            count++;
        }
        return count;
    }

    /// <summary>バッファした削除行と追加行を対にして行一覧へ書き出し、バッファをクリアする。対にした行は、行の中で変わった範囲も求める。</summary>
    /// <param name="rows">書き出し先の行一覧。</param>
    /// <param name="deleted">バッファした削除行。</param>
    /// <param name="added">バッファした追加行。</param>
    private static void FlushChanges(List<SideBySideRow> rows, List<DiffLine> deleted, List<DiffLine> added) {
        var count = Math.Max(deleted.Count, added.Count);
        for (var i = 0; i < count; i++) {
            var left = i < deleted.Count
                ? new SideBySideCell(deleted[i].OldNumber!.Value, deleted[i].Text, DiffLineKind.Deleted)
                : null;
            var right = i < added.Count
                ? new SideBySideCell(added[i].NewNumber!.Value, added[i].Text, DiffLineKind.Added)
                : null;
            if (left is not null && right is not null && InlineDiff.Compute(left.Text, right.Text) is { } changes) {
                left = left with { Changes = changes.Old };
                right = right with { Changes = changes.New };
            }
            rows.Add(new SideBySideRow(left, right, false));
        }
        deleted.Clear();
        added.Clear();
    }
}
