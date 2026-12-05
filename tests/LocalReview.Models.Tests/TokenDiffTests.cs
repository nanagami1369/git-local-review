namespace LocalReview.Models.Tests;

public sealed class TokenDiffTests {
    [Fact]
    public void 共通する要素の位置を両方の昇順で返す() {
        var matches = TokenDiff.Match([1, 2, 3, 4], [1, 3, 4, 5], long.MaxValue);

        Assert.Equal([(0, 0), (2, 1), (3, 2)], matches);
    }

    [Fact]
    public void 片方が空なら共通する要素はない() {
        Assert.Empty(TokenDiff.Match([], [1, 2], long.MaxValue)!);
        Assert.Empty(TokenDiff.Match([1, 2], [], long.MaxValue)!);
    }

    [Fact]
    public void 手間が上限を超えたら結果を返さない() {
        var oldItems = Enumerable.Range(0, 200).ToList();
        var newItems = Enumerable.Range(1000, 200).ToList();

        Assert.Null(TokenDiff.Match(oldItems, newItems, 1_000));
    }

    [Fact]
    public void ランダムな列で最長共通部分列の長さが表を使う求め方と一致する() {
        var random = new Random(20261205);
        for (var trial = 0; trial < 500; trial++) {
            var oldItems = RandomItems(random);
            var newItems = RandomItems(random);

            var matches = TokenDiff.Match(oldItems, newItems, long.MaxValue)!;

            Assert.Equal(LongestCommonLength(oldItems, newItems), matches.Count);
            for (var i = 0; i < matches.Count; i++) {
                Assert.Equal(oldItems[matches[i].Old], newItems[matches[i].New]);
                if (i > 0) {
                    Assert.True(matches[i - 1].Old < matches[i].Old && matches[i - 1].New < matches[i].New);
                }
            }
        }
    }

    private static List<int> RandomItems(Random random) {
        var count = random.Next(0, 30);
        return [.. Enumerable.Range(0, count).Select(_ => random.Next(1, 5))];
    }

    private static int LongestCommonLength(List<int> oldItems, List<int> newItems) {
        var lengths = new int[oldItems.Count + 1, newItems.Count + 1];
        for (var oldIndex = oldItems.Count - 1; oldIndex >= 0; oldIndex--) {
            for (var newIndex = newItems.Count - 1; newIndex >= 0; newIndex--) {
                lengths[oldIndex, newIndex] = oldItems[oldIndex] == newItems[newIndex]
                    ? lengths[oldIndex + 1, newIndex + 1] + 1
                    : Math.Max(lengths[oldIndex + 1, newIndex], lengths[oldIndex, newIndex + 1]);
            }
        }
        return lengths[0, 0];
    }
}
