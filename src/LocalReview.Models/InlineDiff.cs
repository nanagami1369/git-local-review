namespace LocalReview.Models;

/// <summary>行の中の範囲。位置と長さは UTF-16 のコード単位で数える（JavaScript の文字列の添字と同じ）。</summary>
/// <param name="Start">範囲の始まりの位置。</param>
/// <param name="Length">範囲の長さ。</param>
public sealed record TextSpan(int Start, int Length);

/// <summary>削除行と追加行を比べた結果。</summary>
/// <param name="Changes">行の中で変わった範囲。</param>
/// <param name="Similarity">似ている度合い。空白を除く文字数で、共通する部分が両方の行の平均に占める割合（0〜1）。</param>
public sealed record InlineComparison(InlineChanges Changes, double Similarity);

/// <summary>対にした削除行と追加行の、行の中で変わった範囲。</summary>
/// <param name="Old">削除行の中で変わった範囲。</param>
/// <param name="New">追加行の中で変わった範囲。</param>
public sealed record InlineChanges(IReadOnlyList<TextSpan> Old, IReadOnlyList<TextSpan> New);

/// <summary>
/// 削除行と追加行を語の単位で比べ、行の中で変わった範囲を求める。
/// 語は、英数字と _ の続き、空白の続き、それ以外の1文字（記号や日本語の1文字）とする。
/// </summary>
public static class InlineDiff {
    /// <summary>比べる語の数の積の上限。これを超える長い行は比べない（計算量が語の数の積に比例するため）。</summary>
    private const int MaxTokenProduct = 250_000;

    /// <summary>
    /// 共通する部分の割合の下限。空白を除く文字数で、共通する部分が両方の行の平均のこれ未満なら、別の行どうしとみなして比べない。
    /// 削除行と追加行を対にするときも、この割合に満たない組は対の候補にしない。
    /// </summary>
    private const double MinCommonRatio = 0.4;

    /// <summary>削除行と追加行の、行の中で変わった範囲を求める。</summary>
    /// <param name="oldText">削除行の内容。</param>
    /// <param name="newText">追加行の内容。</param>
    /// <returns>変わった範囲。行が長すぎるか、共通する部分が少なすぎるときは <see langword="null"/>（行全体が変わったものとして扱う）。</returns>
    public static InlineChanges? Compute(string oldText, string newText) {
        return Compare(oldText, newText)?.Changes;
    }

    /// <summary>行を語に分けたときの語の数を数える。比べる手間の見積もりに使う。</summary>
    /// <param name="text">行の内容。</param>
    /// <returns>語の数。</returns>
    public static int CountTokens(string text) {
        return Tokenize(text).Count;
    }

    /// <summary>削除行と追加行を比べ、行の中で変わった範囲と、似ている度合いを求める。</summary>
    /// <param name="oldText">削除行の内容。</param>
    /// <param name="newText">追加行の内容。</param>
    /// <returns>比べた結果。行が長すぎるか、共通する部分が少なすぎるときは <see langword="null"/>（別の行どうしとみなす）。</returns>
    public static InlineComparison? Compare(string oldText, string newText) {
        var oldTokens = Tokenize(oldText);
        var newTokens = Tokenize(newText);
        if ((long)oldTokens.Count * newTokens.Count > MaxTokenProduct) {
            return null;
        }
        var (oldCommon, newCommon) = FindCommonTokens(oldText, oldTokens, newText, newTokens);
        var commonLength = 0;
        for (var i = 0; i < oldTokens.Count; i++) {
            if (oldCommon[i]) {
                commonLength += CountNonWhiteSpace(oldText, oldTokens[i]);
            }
        }
        var averageLength = (CountNonWhiteSpace(oldText, new TextSpan(0, oldText.Length)) + CountNonWhiteSpace(newText, new TextSpan(0, newText.Length))) / 2.0;
        if (averageLength > 0 && commonLength < averageLength * MinCommonRatio) {
            return null;
        }
        var changes = new InlineChanges(CollectChanges(oldTokens, oldCommon), CollectChanges(newTokens, newCommon));
        return new InlineComparison(changes, averageLength > 0 ? Math.Min(1.0, commonLength / averageLength) : 1.0);
    }

    /// <summary>行を語に分ける。</summary>
    /// <param name="text">行の内容。</param>
    /// <returns>語の範囲の一覧。行の先頭から順に、隙間なく並ぶ。</returns>
    private static List<TextSpan> Tokenize(string text) {
        var tokens = new List<TextSpan>();
        var position = 0;
        while (position < text.Length) {
            var start = position;
            var character = text[position];
            if (IsWordCharacter(character)) {
                while (position < text.Length && IsWordCharacter(text[position])) {
                    position++;
                }
            } else if (char.IsWhiteSpace(character)) {
                while (position < text.Length && char.IsWhiteSpace(text[position])) {
                    position++;
                }
            } else if (char.IsHighSurrogate(character) && position + 1 < text.Length && char.IsLowSurrogate(text[position + 1])) {
                position += 2;
            } else {
                position++;
            }
            tokens.Add(new TextSpan(start, position - start));
        }
        return tokens;
    }

    /// <summary>語を作る文字（ASCII の英数字と _）か判定する。</summary>
    /// <param name="character">判定する文字。</param>
    /// <returns>語を作る文字なら <see langword="true"/>。</returns>
    private static bool IsWordCharacter(char character) {
        return char.IsAsciiLetterOrDigit(character) || character == '_';
    }

    /// <summary>最長共通部分列で、両方の行に共通する語を求める。</summary>
    /// <param name="oldText">削除行の内容。</param>
    /// <param name="oldTokens">削除行の語。</param>
    /// <param name="newText">追加行の内容。</param>
    /// <param name="newTokens">追加行の語。</param>
    /// <returns>それぞれの語が共通する部分に含まれるか。</returns>
    private static (bool[] Old, bool[] New) FindCommonTokens(string oldText, List<TextSpan> oldTokens, string newText, List<TextSpan> newTokens) {
        var oldCount = oldTokens.Count;
        var newCount = newTokens.Count;
        // lengths[i, j] は、削除行の i 番目以降と追加行の j 番目以降の最長共通部分列の長さ。
        var lengths = new int[oldCount + 1, newCount + 1];
        for (var oldIndex = oldCount - 1; oldIndex >= 0; oldIndex--) {
            for (var newIndex = newCount - 1; newIndex >= 0; newIndex--) {
                lengths[oldIndex, newIndex] = TokenEquals(oldText, oldTokens[oldIndex], newText, newTokens[newIndex])
                    ? lengths[oldIndex + 1, newIndex + 1] + 1
                    : Math.Max(lengths[oldIndex + 1, newIndex], lengths[oldIndex, newIndex + 1]);
            }
        }
        var oldCommon = new bool[oldCount];
        var newCommon = new bool[newCount];
        var (oldPosition, newPosition) = (0, 0);
        while (oldPosition < oldCount && newPosition < newCount) {
            if (TokenEquals(oldText, oldTokens[oldPosition], newText, newTokens[newPosition])) {
                oldCommon[oldPosition++] = true;
                newCommon[newPosition++] = true;
            } else if (lengths[oldPosition + 1, newPosition] >= lengths[oldPosition, newPosition + 1]) {
                oldPosition++;
            } else {
                newPosition++;
            }
        }
        return (oldCommon, newCommon);
    }

    /// <summary>2つの語が同じか判定する。</summary>
    /// <param name="oldText">削除行の内容。</param>
    /// <param name="oldToken">削除行の語。</param>
    /// <param name="newText">追加行の内容。</param>
    /// <param name="newToken">追加行の語。</param>
    /// <returns>同じ文字列なら <see langword="true"/>。</returns>
    private static bool TokenEquals(string oldText, TextSpan oldToken, string newText, TextSpan newToken) {
        return oldText.AsSpan(oldToken.Start, oldToken.Length).SequenceEqual(newText.AsSpan(newToken.Start, newToken.Length));
    }

    /// <summary>範囲の中の、空白でない文字の数を数える。</summary>
    /// <param name="text">行の内容。</param>
    /// <param name="span">数える範囲。</param>
    /// <returns>空白でない文字の数。</returns>
    private static int CountNonWhiteSpace(string text, TextSpan span) {
        var count = 0;
        foreach (var character in text.AsSpan(span.Start, span.Length)) {
            if (!char.IsWhiteSpace(character)) {
                count++;
            }
        }
        return count;
    }

    /// <summary>共通する部分に含まれない語を、続いているものはまとめて範囲にする。</summary>
    /// <param name="tokens">語の一覧。</param>
    /// <param name="common">それぞれの語が共通する部分に含まれるか。</param>
    /// <returns>変わった範囲の一覧。</returns>
    private static List<TextSpan> CollectChanges(List<TextSpan> tokens, bool[] common) {
        var changes = new List<TextSpan>();
        for (var i = 0; i < tokens.Count; i++) {
            if (common[i]) {
                continue;
            }
            var last = changes.Count > 0 ? changes[^1] : null;
            if (last is not null && last.Start + last.Length == tokens[i].Start) {
                changes[^1] = last with { Length = last.Length + tokens[i].Length };
            } else {
                changes.Add(tokens[i]);
            }
        }
        return changes;
    }
}
