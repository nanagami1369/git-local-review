using System.Text;

namespace LocalReview.Cli;

/// <summary>標準入力の読み取り。</summary>
public static class StandardInput {
    /// <summary>リダイレクトされた標準入力をすべて読む。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>読んだ文字列。標準入力がリダイレクトされていなければ <see langword="null"/>。</returns>
    public static async Task<string?> ReadAsync(CancellationToken cancellationToken) {
        if (!Console.IsInputRedirected) {
            return null;
        }
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        return await reader.ReadToEndAsync(cancellationToken);
    }
}
