using System.Text.Json.Serialization.Metadata;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Infrastructure.IO;

/// <summary>
/// 一覧を1つの JSON ファイルに保存する。書き込むのはサーバーのプロセスだけなので、最後に読み書きした内容をメモリーに持って使い回す。
/// </summary>
/// <typeparam name="TBook">一覧の型。</typeparam>
/// <param name="path">ファイルの絶対パス。</param>
/// <param name="typeInfo">一覧の JSON 情報。</param>
/// <param name="empty">ファイルがない、または壊れているときに使う空の一覧。</param>
public abstract class BookFileStore<TBook>(string path, JsonTypeInfo<TBook> typeInfo, TBook empty) : IBookStore<TBook> where TBook : class {
    /// <summary>ファイルの絶対パス。</summary>
    private readonly string _path = path;

    /// <summary>一覧の JSON 情報。</summary>
    private readonly JsonTypeInfo<TBook> _typeInfo = typeInfo;

    /// <summary>ファイルがない、または壊れているときに使う空の一覧。</summary>
    private readonly TBook _empty = empty;

    /// <summary>読み書きを直列化するロック。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>最後に読み書きした内容。</summary>
    private TBook? _cached;

    /// <inheritdoc/>
    public async Task<TBook> LoadAsync(CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            return Read();
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<TResult> UpdateAsync<TResult>(Func<TBook, (TBook Book, TResult Result)> update, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            var (book, result) = update(Read());
            JsonFile.Write(_path, book, _typeInfo);
            _cached = book;
            return result;
        } finally {
            _gate.Release();
        }
    }

    /// <summary>一覧を読む。ファイルがない、または壊れていれば空として扱う。</summary>
    /// <returns>一覧。</returns>
    private TBook Read() {
        return _cached ??= JsonFile.Read(_path, _typeInfo) ?? _empty;
    }
}

/// <summary>PR を <c>pulls.json</c> に保存する。</summary>
/// <param name="directory">ステートファイルを置くフォルダー。</param>
public sealed class PullFileStore(AppDirectory directory)
    : BookFileStore<PullBook>(directory.GetFilePath("pulls.json"), StoreJsonContext.Default.PullBook, PullBook.Empty);

/// <summary>すべての PR のスレッドを <c>threads.json</c> に保存する。</summary>
/// <param name="directory">ステートファイルを置くフォルダー。</param>
public sealed class ThreadFileStore(AppDirectory directory)
    : BookFileStore<ThreadBook>(directory.GetFilePath("threads.json"), StoreJsonContext.Default.ThreadBook, ThreadBook.Empty);
