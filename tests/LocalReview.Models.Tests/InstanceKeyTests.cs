namespace LocalReview.Models.Tests;

public sealed class InstanceKeyTests {
    [Fact]
    public void 区切り文字と大文字小文字と末尾の区切りが違っても同じキーになる() {
        var expected = InstanceKey.FromWorkTreeRoot(@"C:\Source\my-app");

        Assert.Equal(expected, InstanceKey.FromWorkTreeRoot("C:/Source/my-app"));
        Assert.Equal(expected, InstanceKey.FromWorkTreeRoot(@"c:\source\MY-APP\"));
    }

    [Fact]
    public void 別の作業ツリーは別のキーになる() {
        Assert.NotEqual(
            InstanceKey.FromWorkTreeRoot(@"C:\Source\my-app"),
            InstanceKey.FromWorkTreeRoot(@"C:\Source\my-app-worktree"));
    }

    [Fact]
    public void キーは16桁の小文字16進数() {
        var key = InstanceKey.FromWorkTreeRoot(@"C:\Source\my-app");

        Assert.Matches("^[0-9a-f]{16}$", key);
    }
}
