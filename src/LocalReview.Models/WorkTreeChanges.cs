namespace LocalReview.Models;

/// <summary>作業ツリーで変更されたパスの種類。</summary>
public enum ChangedPathKind {
    /// <summary>差分に影響しない。<c>.git</c> 配下のオブジェクト、インデックス、ロックファイルなど。</summary>
    Irrelevant,

    /// <summary>ブランチや HEAD の参照。コミット、チェックアウト、fetch で変わり、範囲の解決結果に影響する。</summary>
    GitReference,

    /// <summary>作業ツリーのファイル。.gitignore で除外されていなければ差分に影響する。</summary>
    WorkTreeFile,
}

/// <summary>作業ツリーの変更が差分に影響するかを判定する。</summary>
public static class WorkTreeChanges {
    /// <summary>git のメタデータを置くフォルダーの接頭辞。</summary>
    private const string GitDirectoryPrefix = ".git/";

    /// <summary>変更されたパスの種類を判定する。</summary>
    /// <param name="relativePath">作業ツリーのルートからの相対パス。区切り文字は <c>/</c> と <c>\</c> のどちらでもよい。</param>
    /// <returns>パスの種類。</returns>
    public static ChangedPathKind Classify(string relativePath) {
        var path = relativePath.Replace('\\', '/');
        if (path.Length == 0 || path == ".git") {
            return ChangedPathKind.Irrelevant;
        }
        if (!path.StartsWith(GitDirectoryPrefix, StringComparison.Ordinal)) {
            return ChangedPathKind.WorkTreeFile;
        }
        // 参照は「.lock に書いてから名前を変える」手順で更新されるので、名前の変更後の本体だけを見る。
        var inner = path[GitDirectoryPrefix.Length..];
        if (inner.EndsWith(".lock", StringComparison.Ordinal)) {
            return ChangedPathKind.Irrelevant;
        }
        return inner is "HEAD" or "packed-refs" || inner.StartsWith("refs/", StringComparison.Ordinal)
            ? ChangedPathKind.GitReference
            : ChangedPathKind.Irrelevant;
    }
}
