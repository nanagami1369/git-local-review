using System.Text.Json.Serialization;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Infrastructure.IO;

/// <summary><c>review.json</c> の内容。</summary>
/// <param name="Selections">ブランチ名をキーにした範囲セレクターの選択。</param>
/// <param name="Marks">ファイルのステータスの記録。</param>
/// <param name="LastFile">UI で最後に開いたファイルのパス。</param>
public sealed record ReviewStateDocument(Dictionary<string, ReviewSelection>? Selections, List<ReviewMark>? Marks, string? LastFile = null);

/// <summary>レビューの状態を <c>review.json</c> に保存する。書き込むのはサーバーのプロセスだけ。</summary>
/// <param name="directory">ステートファイルを置くフォルダー。</param>
public sealed class ReviewStateFileStore(InstanceDirectory directory) : IReviewStateStore {
    /// <summary>状態を書くファイル名。</summary>
    private const string FileName = "review.json";

    /// <summary>ステートファイルを置くフォルダー。</summary>
    private readonly InstanceDirectory _directory = directory;

    /// <summary>読み書きを直列化するロック。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <inheritdoc/>
    public async Task<ReviewSelection?> LoadSelectionAsync(string branchKey, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            return Read().Selections!.GetValueOrDefault(branchKey);
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task SaveSelectionAsync(string branchKey, ReviewSelection selection, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            var document = Read();
            document.Selections![branchKey] = selection;
            Write(document);
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ReviewMark>> LoadMarksAsync(CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            return Read().Marks!;
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task SaveMarkAsync(ReviewMark mark, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            var document = Read();
            Write(document with { Marks = [.. ReviewMarks.Apply(document.Marks!, mark)] });
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<string?> LoadLastFileAsync(CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            return Read().LastFile;
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task SaveLastFileAsync(string path, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            var document = Read();
            // ファイルを開くたびに呼ばれるので、変わっていなければ書き込まない。
            if (!string.Equals(document.LastFile, path, StringComparison.Ordinal)) {
                Write(document with { LastFile = path });
            }
        } finally {
            _gate.Release();
        }
    }

    /// <summary>ステートファイルを読む。ない項目は空で補い、壊れたファイルは空として扱う。</summary>
    /// <returns>ステートファイルの内容。<see cref="ReviewStateDocument.Selections"/> と <see cref="ReviewStateDocument.Marks"/> は必ず値を持つ。</returns>
    private ReviewStateDocument Read() {
        var document = JsonFile.Read(_directory.GetFilePath(FileName), StoreJsonContext.Default.ReviewStateDocument);
        return new ReviewStateDocument(
            new Dictionary<string, ReviewSelection>(document?.Selections ?? [], StringComparer.Ordinal),
            [.. document?.Marks ?? []],
            document?.LastFile);
    }

    /// <summary>ステートファイルを書く。</summary>
    /// <param name="document">書く内容。</param>
    private void Write(ReviewStateDocument document) {
        JsonFile.Write(_directory.GetFilePath(FileName), document, StoreJsonContext.Default.ReviewStateDocument);
    }
}

/// <summary>ステートファイルの JSON シリアライズ情報。Native AOT のためにソース生成する。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    WriteIndented = true)]
[JsonSerializable(typeof(ReviewStateDocument))]
[JsonSerializable(typeof(InstanceInfo))]
[JsonSerializable(typeof(ThreadBook))]
internal sealed partial class StoreJsonContext : JsonSerializerContext;
