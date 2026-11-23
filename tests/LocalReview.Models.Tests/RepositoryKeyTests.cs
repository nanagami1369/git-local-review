namespace LocalReview.Models.Tests;

public sealed class RepositoryKeyTests {
    [Fact]
    public void 区切り文字と大文字小文字と末尾の区切りが違っても同じキーになる() {
        var expected = RepositoryKey.FromCommonDirectory(@"C:\Source\my-app\.git");

        Assert.Equal(expected, RepositoryKey.FromCommonDirectory("C:/Source/my-app/.git"));
        Assert.Equal(expected, RepositoryKey.FromCommonDirectory(@"c:\source\MY-APP\.GIT\"));
    }

    [Fact]
    public void 別のリポジトリは別のキーになる() {
        Assert.NotEqual(
            RepositoryKey.FromCommonDirectory(@"C:\Source\my-app\.git"),
            RepositoryKey.FromCommonDirectory(@"C:\Source\my-app-clone\.git"));
    }

    [Fact]
    public void キーは16桁の小文字16進数() {
        var key = RepositoryKey.FromCommonDirectory(@"C:\Source\my-app\.git");

        Assert.Matches("^[0-9a-f]{16}$", key);
    }
}
