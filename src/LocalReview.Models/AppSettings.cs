namespace LocalReview.Models;

/// <summary>ユーザーごとの設定。サーバー全体で1つ。</summary>
/// <param name="UseRemotePulls">PR の状態に「リモート PR」を使うなら <see langword="true"/>。無効のときは、リモート PR の PR を UI でアクティブと一緒に出す。</param>
public sealed record AppSettings(bool UseRemotePulls) {
    /// <summary>設定がまだ保存されていないときの値。</summary>
    public static AppSettings Default { get; } = new(UseRemotePulls: false);
}
