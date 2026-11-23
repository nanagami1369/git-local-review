namespace LocalReview.Models;

/// <summary>差分の1行の種類。</summary>
public enum DiffLineKind {
    /// <summary>変更のない行。</summary>
    Context,

    /// <summary>old 側にだけある行。</summary>
    Deleted,

    /// <summary>new 側にだけある行。</summary>
    Added,
}

/// <summary>差分の1行。</summary>
/// <param name="Kind">行の種類。</param>
/// <param name="OldNumber">old 側の行番号。old 側にない行は <see langword="null"/>。</param>
/// <param name="NewNumber">new 側の行番号。new 側にない行は <see langword="null"/>。</param>
/// <param name="Text">行の内容。改行文字は含まない。</param>
public sealed record DiffLine(DiffLineKind Kind, int? OldNumber, int? NewNumber, string Text);

/// <summary>差分の1つのまとまり（ハンク）。</summary>
/// <param name="OldStart">old 側の開始行番号。</param>
/// <param name="NewStart">new 側の開始行番号。</param>
/// <param name="Lines">ハンクに含まれる行。</param>
public sealed record DiffHunk(int OldStart, int NewStart, IReadOnlyList<DiffLine> Lines);

/// <summary>1ファイルの差分。</summary>
/// <param name="IsBinary">バイナリファイルなら <see langword="true"/>。このとき <paramref name="Hunks"/> は空。</param>
/// <param name="Hunks">ハンクの一覧。</param>
public sealed record FileDiff(bool IsBinary, IReadOnlyList<DiffHunk> Hunks) {
    /// <summary>バイナリファイルの差分。</summary>
    public static FileDiff Binary { get; } = new(true, []);

    /// <summary>行の変更がない差分。</summary>
    public static FileDiff Empty { get; } = new(false, []);
}
