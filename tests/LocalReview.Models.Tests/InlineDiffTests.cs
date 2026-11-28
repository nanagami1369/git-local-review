namespace LocalReview.Models.Tests;

public sealed class InlineDiffTests {
    [Fact]
    public void 変わった語だけを範囲にする() {
        var changes = InlineDiff.Compute("var count = items.Count;", "var count = items.Length;");

        Assert.NotNull(changes);
        Assert.Equal([new TextSpan(18, 5)], changes.Old);
        Assert.Equal([new TextSpan(18, 6)], changes.New);
    }

    [Fact]
    public void 続いている変わった語は1つの範囲にまとめる() {
        var changes = InlineDiff.Compute("call(a, b);", "call(x + y, b);");

        Assert.NotNull(changes);
        Assert.Equal([new TextSpan(5, 1)], changes.Old);
        Assert.Equal([new TextSpan(5, 5)], changes.New);
    }

    [Fact]
    public void 片側にだけある語は反対側に範囲を作らない() {
        var changes = InlineDiff.Compute("return value;", "return value ?? 0;");

        Assert.NotNull(changes);
        Assert.Empty(changes.Old);
        Assert.Equal([new TextSpan(12, 5)], changes.New);
    }

    [Fact]
    public void 日本語は1文字ずつ比べる() {
        var changes = InlineDiff.Compute("// 行を数える", "// 列を数える");

        Assert.NotNull(changes);
        Assert.Equal([new TextSpan(3, 1)], changes.Old);
        Assert.Equal([new TextSpan(3, 1)], changes.New);
    }

    [Fact]
    public void サロゲートペアは分けない() {
        var changes = InlineDiff.Compute("a 😀 b", "a 😃 b");

        Assert.NotNull(changes);
        Assert.Equal([new TextSpan(2, 2)], changes.Old);
        Assert.Equal([new TextSpan(2, 2)], changes.New);
    }

    [Fact]
    public void 字下げだけの変更は空白の範囲になる() {
        var changes = InlineDiff.Compute("value;", "    value;");

        Assert.NotNull(changes);
        Assert.Empty(changes.Old);
        Assert.Equal([new TextSpan(0, 4)], changes.New);
    }

    [Fact]
    public void 共通する部分が少なすぎる行どうしは比べない() {
        var changes = InlineDiff.Compute("public int Count { get; }", "// TODO: remove this later");

        Assert.Null(changes);
    }

    [Fact]
    public void 長すぎる行は比べない() {
        var oldText = string.Join(" ", Enumerable.Repeat("a", 600));
        var newText = string.Join(" ", Enumerable.Repeat("b", 600));

        Assert.Null(InlineDiff.Compute(oldText, newText));
    }
}
