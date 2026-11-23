namespace LocalReview.Models;

/// <summary>ファイルの変更の種類。</summary>
public enum FileChangeKind {
    /// <summary>追加。未追跡のファイルも含む。</summary>
    Added,

    /// <summary>削除。</summary>
    Deleted,

    /// <summary>内容の変更。</summary>
    Modified,

    /// <summary>名前の変更。内容の変更を伴うこともある。</summary>
    Renamed,

    /// <summary>コピー。</summary>
    Copied,

    /// <summary>種類の変更（通常ファイルからシンボリックリンクへの変更など）。</summary>
    TypeChanged,
}

/// <summary>範囲内で変更された1ファイルの概要。</summary>
/// <param name="Path">new 側のパス。作業ツリーのルートからの相対パスで、区切り文字は <c>/</c>。</param>
/// <param name="OldPath">old 側のパス。名前の変更やコピーのときだけ値を持つ。</param>
/// <param name="Kind">変更の種類。</param>
/// <param name="Additions">追加行数。バイナリのときは <see langword="null"/>。</param>
/// <param name="Deletions">削除行数。バイナリのときは <see langword="null"/>。</param>
/// <param name="IsBinary">バイナリファイルなら <see langword="true"/>。</param>
/// <param name="IsUntracked">git がまだ追跡していないファイルなら <see langword="true"/>。</param>
/// <param name="ContentId">
/// new 側の内容の ID。内容が同じなら同じ値になる。通常は git の blob の SHA（<c>git hash-object</c> と同じ値）、
/// 削除は <c>deleted:</c> + 削除前の blob の SHA、submodule は <c>commit:</c> + コミットの SHA。算出できなければ <see langword="null"/>。
/// </param>
public sealed record FileChange(
    string Path,
    string? OldPath,
    FileChangeKind Kind,
    int? Additions,
    int? Deletions,
    bool IsBinary,
    bool IsUntracked,
    string? ContentId = null);
