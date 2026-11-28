namespace LocalReview.Applications;

/// <summary>フォルダーの中のファイルの変更を監視する。</summary>
public interface IDirectoryWatcher {
    /// <summary>監視を開始する。</summary>
    /// <param name="root">監視するフォルダー。配下のフォルダーも含める。</param>
    /// <param name="onChanged">
    /// 変更を受け取る処理。引数は <paramref name="root"/> からの相対パスで、区切り文字は <c>/</c>。
    /// 変更イベントを取りこぼしてどこが変わったか分からないときは <see langword="null"/>。
    /// </param>
    /// <returns>破棄すると監視を終える。</returns>
    IDisposable Start(string root, Action<string?> onChanged);
}
