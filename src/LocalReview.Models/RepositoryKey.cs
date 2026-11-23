using System.Security.Cryptography;
using System.Text;

namespace LocalReview.Models;

/// <summary>リポジトリを識別するキー。</summary>
public static class RepositoryKey {
    /// <summary>リポジトリの共通フォルダー（<c>git rev-parse --git-common-dir</c>）のパスからキーを作る。</summary>
    /// <param name="commonDirectory">共通フォルダーの絶対パス。区切り文字は <c>/</c> と <c>\</c> のどちらでもよい。</param>
    /// <returns>正規化したパスの SHA-256 の先頭16桁（小文字の16進数）。</returns>
    public static string FromCommonDirectory(string commonDirectory) {
        var normalized = Normalize(commonDirectory);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(hash)[..16];
    }

    /// <summary>パスを正規化する。区切り文字を <c>\</c> にそろえ、末尾の区切り文字を除き、大文字にする。</summary>
    /// <param name="path">正規化するパス。</param>
    /// <returns>正規化したパス。</returns>
    public static string Normalize(string path) {
        var unified = path.Replace('/', '\\').TrimEnd('\\');
        return unified.ToUpperInvariant();
    }
}
