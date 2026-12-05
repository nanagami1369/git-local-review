namespace LocalReview.Models;

/// <summary>続いている削除行と追加行のうち、対にした2行と、その行の中で変わった範囲。</summary>
/// <param name="OldIndex">削除行の位置（ブロックの中での位置）。</param>
/// <param name="NewIndex">追加行の位置（ブロックの中での位置）。</param>
/// <param name="Changes">行の中で変わった範囲。</param>
public sealed record AlignedLinePair(int OldIndex, int NewIndex, InlineChanges Changes);

/// <summary>
/// 続いている削除行と追加行を、似ている行どうしで対にする。
/// ブロック全体を1回だけ語の単位で比べ（<see cref="TokenDiff"/>）、共通する語がつないでいる行どうしを対にする。
/// 共通する語は上から順につながるので、対も順番を崩さない。
/// 行の中で変わった範囲は、対にした2行だけで比べ直して求める（<see cref="InlineDiff"/>）。ブロック全体の比べ方では、行末の ; のような語が別の行の同じ語と結びつくことがあり、範囲がずれるため。
/// </summary>
public static class ChangeBlockAligner {
    /// <summary>
    /// 比べる手間の上限。手間は「語の数の合計 × 違いの量」に比例する。
    /// 似ている行の大きなブロックは収まり、まったく別物のブロックだけがこれを超える。
    /// </summary>
    public const long MaxWork = 5_000_000;

    /// <summary>行の区切りを表す語の番号。行の中の語とは別の番号にする。</summary>
    private const int LineBreak = 0;

    /// <summary>削除行と追加行を対にする。</summary>
    /// <param name="oldLines">削除行の内容。</param>
    /// <param name="newLines">追加行の内容。</param>
    /// <returns>対にした行。上から順。比べる手間が上限を超えたら <see langword="null"/>。</returns>
    public static IReadOnlyList<AlignedLinePair>? Align(IReadOnlyList<string> oldLines, IReadOnlyList<string> newLines) {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var oldSide = Side.Create(oldLines, ids);
        var newSide = Side.Create(newLines, ids);
        var matches = TokenDiff.Match(oldSide.Items, newSide.Items, MaxWork);
        if (matches is null) {
            return null;
        }

        // 共通する語ごとに、相手の行を記録し、行の組ごとに共通する文字数（空白を除く）を足す。
        var commonLengths = new Dictionary<(int Old, int New), int>();
        foreach (var (oldItem, newItem) in matches) {
            var oldLine = oldSide.LineOf[oldItem];
            var newLine = newSide.LineOf[newItem];
            if (oldLine < 0 || newLine < 0) {
                continue;
            }
            oldSide.PartnerOf[oldItem] = newLine;
            newSide.PartnerOf[newItem] = oldLine;
            var length = oldSide.NonWhiteSpaceOf[oldItem];
            if (length > 0) {
                commonLengths[(oldLine, newLine)] = commonLengths.GetValueOrDefault((oldLine, newLine)) + length;
            }
        }

        var candidates = commonLengths
            .Select(entry => (entry.Key.Old, entry.Key.New, Similarity: Similarity(entry.Value, oldSide.LineLengths[entry.Key.Old], newSide.LineLengths[entry.Key.New])))
            .Where(candidate => candidate.Similarity >= InlineDiff.MinCommonRatio)
            .OrderBy(candidate => candidate.Old)
            .ThenBy(candidate => candidate.New)
            .ToList();
        return [.. SelectPairs(candidates).Select(candidate => new AlignedLinePair(
            candidate.Old,
            candidate.New,
            InlineDiff.Compute(oldLines[candidate.Old], newLines[candidate.New])
                ?? new InlineChanges(oldSide.ChangesOf(candidate.Old, candidate.New), newSide.ChangesOf(candidate.New, candidate.Old))))];
    }

    /// <summary>似ている度合い。共通する文字数が、2行の文字数（空白を除く）の平均に占める割合。</summary>
    /// <param name="commonLength">共通する文字数。</param>
    /// <param name="oldLength">削除行の文字数。</param>
    /// <param name="newLength">追加行の文字数。</param>
    /// <returns>0〜1 の割合。</returns>
    private static double Similarity(int commonLength, int oldLength, int newLength) {
        var average = (oldLength + newLength) / 2.0;
        return average > 0 ? Math.Min(1.0, commonLength / average) : 0;
    }

    /// <summary>
    /// 候補の組から、1つの行が2つの組に入らず、順番を崩さない組を、似ている度合いの合計が最も大きくなるように選ぶ。
    /// </summary>
    /// <param name="candidates">候補の組。削除行、追加行の順に並べたもの。</param>
    /// <returns>選んだ組。上から順。</returns>
    private static List<(int Old, int New, double Similarity)> SelectPairs(List<(int Old, int New, double Similarity)> candidates) {
        // best[i] は、i 番目の候補を最後に選んだときの合計の最大。previous[i] はその1つ前に選んだ候補。
        var best = new double[candidates.Count];
        var previous = new int[candidates.Count];
        var last = -1;
        for (var i = 0; i < candidates.Count; i++) {
            best[i] = candidates[i].Similarity;
            previous[i] = -1;
            for (var j = i - 1; j >= 0; j--) {
                if (candidates[j].Old < candidates[i].Old && candidates[j].New < candidates[i].New && best[j] + candidates[i].Similarity > best[i]) {
                    best[i] = best[j] + candidates[i].Similarity;
                    previous[i] = j;
                }
            }
            if (last < 0 || best[i] > best[last]) {
                last = i;
            }
        }
        var selected = new List<(int, int, double)>();
        for (var i = last; i >= 0; i = previous[i]) {
            selected.Add(candidates[i]);
        }
        selected.Reverse();
        return selected;
    }

    /// <summary>削除行か追加行の側。行を語に分け、語ごとに番号と、属する行を持つ。</summary>
    private sealed class Side {
        /// <summary>行ごとの語。</summary>
        private readonly List<List<TextSpan>> _tokens;

        /// <summary>行ごとの、列の中での最初の語の位置。</summary>
        private readonly List<int> _firstItem;

        /// <summary>側を作る。</summary>
        /// <param name="tokens">行ごとの語。</param>
        /// <param name="firstItem">行ごとの、列の中での最初の語の位置。</param>
        /// <param name="items">語の番号の列。</param>
        /// <param name="lineOf">列の位置ごとの行。行の区切りは -1。</param>
        /// <param name="nonWhiteSpaceOf">列の位置ごとの、語の空白でない文字数。</param>
        /// <param name="lineLengths">行ごとの、空白でない文字数。</param>
        private Side(List<List<TextSpan>> tokens, List<int> firstItem, List<int> items, List<int> lineOf, List<int> nonWhiteSpaceOf, List<int> lineLengths) {
            _tokens = tokens;
            _firstItem = firstItem;
            Items = items;
            LineOf = lineOf;
            NonWhiteSpaceOf = nonWhiteSpaceOf;
            LineLengths = lineLengths;
            PartnerOf = [.. Enumerable.Repeat(-1, items.Count)];
        }

        /// <summary>語の番号の列。行と行の間に行の区切りを置く。</summary>
        public List<int> Items { get; }

        /// <summary>列の位置ごとの行。行の区切りは -1。</summary>
        public List<int> LineOf { get; }

        /// <summary>列の位置ごとの、語の空白でない文字数。</summary>
        public List<int> NonWhiteSpaceOf { get; }

        /// <summary>行ごとの、空白でない文字数。</summary>
        public List<int> LineLengths { get; }

        /// <summary>列の位置ごとの、共通する語の相手の行。共通していなければ -1。</summary>
        public List<int> PartnerOf { get; }

        /// <summary>行を語に分け、語に番号を振って側を作る。</summary>
        /// <param name="lines">行の内容。</param>
        /// <param name="ids">語の文字列から番号への対応。両方の側で共有する。</param>
        /// <returns>作った側。</returns>
        public static Side Create(IReadOnlyList<string> lines, Dictionary<string, int> ids) {
            var tokens = new List<List<TextSpan>>();
            var firstItem = new List<int>();
            var items = new List<int>();
            var lineOf = new List<int>();
            var nonWhiteSpaceOf = new List<int>();
            var lineLengths = new List<int>();
            for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++) {
                if (lineIndex > 0) {
                    items.Add(LineBreak);
                    lineOf.Add(-1);
                    nonWhiteSpaceOf.Add(0);
                }
                var text = lines[lineIndex];
                var lineTokens = InlineDiff.Tokenize(text);
                tokens.Add(lineTokens);
                firstItem.Add(items.Count);
                var lineLength = 0;
                foreach (var token in lineTokens) {
                    var word = text.Substring(token.Start, token.Length);
                    if (!ids.TryGetValue(word, out var id)) {
                        id = ids.Count + 1;
                        ids.Add(word, id);
                    }
                    var length = InlineDiff.CountNonWhiteSpace(text, token);
                    items.Add(id);
                    lineOf.Add(lineIndex);
                    nonWhiteSpaceOf.Add(length);
                    lineLength += length;
                }
                lineLengths.Add(lineLength);
            }
            return new Side(tokens, firstItem, items, lineOf, nonWhiteSpaceOf, lineLengths);
        }

        /// <summary>行の中で、相手の行と共通しない語の範囲を求める。</summary>
        /// <param name="lineIndex">この側の行。</param>
        /// <param name="partnerLine">対にした相手の行。</param>
        /// <returns>変わった範囲。</returns>
        public List<TextSpan> ChangesOf(int lineIndex, int partnerLine) {
            var lineTokens = _tokens[lineIndex];
            var common = new bool[lineTokens.Count];
            for (var i = 0; i < lineTokens.Count; i++) {
                common[i] = PartnerOf[_firstItem[lineIndex] + i] == partnerLine;
            }
            return InlineDiff.CollectChanges(lineTokens, common);
        }
    }
}
