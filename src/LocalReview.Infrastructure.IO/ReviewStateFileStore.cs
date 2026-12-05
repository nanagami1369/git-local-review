using System.Text.Json.Serialization;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Infrastructure.IO;

/// <summary>1つの PR のレビューの状態。</summary>
/// <param name="Marks">ファイルのステータスの記録。</param>
/// <param name="LastFile">UI で最後に開いたファイルのパス。</param>
public sealed record PullReviewState(List<ReviewMark>? Marks, string? LastFile);

/// <summary><c>review.json</c> の内容。</summary>
/// <param name="Pulls">PR の ID をキーにしたレビューの状態。</param>
public sealed record ReviewStateDocument(Dictionary<string, PullReviewState>? Pulls);

/// <summary>
/// PR ごとのレビューの状態を <c>review.json</c> に保存する。書き込むのはサーバーのプロセスだけなので、最後に読み書きした内容をメモリーに持って使い回す。
/// 変更の一覧を取得するたびに読むので、ファイルから読み直さない。
/// </summary>
/// <param name="directory">ステートファイルを置くフォルダー。</param>
public sealed class ReviewStateFileStore(AppDirectory directory) : IReviewStateStore {
    /// <summary>状態を書くファイル名。</summary>
    private const string FileName = "review.json";

    /// <summary>ステートファイルを置くフォルダー。</summary>
    private readonly AppDirectory _directory = directory;

    /// <summary>読み書きを直列化するロック。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>最後に読み書きした内容。書き換えずに、書き込むときは新しい辞書を作って置き換える。</summary>
    private Dictionary<string, PullReviewState>? _cached;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ReviewMark>> LoadMarksAsync(string pullId, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            return ReadPull(Read(), pullId).Marks!;
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task SaveMarkAsync(string pullId, ReviewMark mark, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            var pulls = Read();
            var state = ReadPull(pulls, pullId);
            pulls[pullId] = state with { Marks = [.. ReviewMarks.Apply(state.Marks!, mark)] };
            Write(pulls);
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<string?> LoadLastFileAsync(string pullId, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            return ReadPull(Read(), pullId).LastFile;
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task SaveLastFileAsync(string pullId, string path, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            var pulls = Read();
            var state = ReadPull(pulls, pullId);
            // ファイルを開くたびに呼ばれるので、変わっていなければ書き込まない。
            if (!string.Equals(state.LastFile, path, StringComparison.Ordinal)) {
                pulls[pullId] = state with { LastFile = path };
                Write(pulls);
            }
        } finally {
            _gate.Release();
        }
    }

    /// <summary>1つの PR の状態を取り出す。記録がなければ空の状態を返す。</summary>
    /// <param name="pulls">すべての PR の状態。</param>
    /// <param name="pullId">PR の ID。</param>
    /// <returns>PR の状態。<see cref="PullReviewState.Marks"/> は必ず値を持つ。</returns>
    private static PullReviewState ReadPull(Dictionary<string, PullReviewState> pulls, string pullId) {
        var state = pulls.GetValueOrDefault(pullId);
        return new PullReviewState([.. state?.Marks ?? []], state?.LastFile);
    }

    /// <summary>ステートファイルを読む。読むのは最初の1回だけ。壊れたファイルは空として扱う。</summary>
    /// <returns>PR の ID をキーにした状態の写し。書き換えても、メモリーに持っている内容は変わらない。</returns>
    private Dictionary<string, PullReviewState> Read() {
        if (_cached is null) {
            var document = JsonFile.Read(_directory.GetFilePath(FileName), StoreJsonContext.Default.ReviewStateDocument);
            _cached = new Dictionary<string, PullReviewState>(document?.Pulls ?? [], StringComparer.Ordinal);
        }
        return new Dictionary<string, PullReviewState>(_cached, StringComparer.Ordinal);
    }

    /// <summary>ステートファイルを書く。</summary>
    /// <param name="pulls">PR の ID をキーにした状態。</param>
    private void Write(Dictionary<string, PullReviewState> pulls) {
        JsonFile.Write(_directory.GetFilePath(FileName), new ReviewStateDocument(pulls), StoreJsonContext.Default.ReviewStateDocument);
        _cached = pulls;
    }
}

/// <summary>ステートファイルの JSON シリアライズ情報。Native AOT のためにソース生成する。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    WriteIndented = true)]
[JsonSerializable(typeof(ReviewStateDocument))]
[JsonSerializable(typeof(InstanceInfo))]
[JsonSerializable(typeof(PullBook))]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class StoreJsonContext : JsonSerializerContext;
