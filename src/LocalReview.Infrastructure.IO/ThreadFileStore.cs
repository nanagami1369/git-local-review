using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Infrastructure.IO;

/// <summary>スレッドを <c>threads.json</c> に保存する。書き込むのはサーバーのプロセスだけ。</summary>
/// <param name="directory">ステートファイルを置くフォルダー。</param>
public sealed class ThreadFileStore(InstanceDirectory directory) : IThreadStore {
    /// <summary>スレッドを書くファイル名。</summary>
    private const string FileName = "threads.json";

    /// <summary>ステートファイルを置くフォルダー。</summary>
    private readonly InstanceDirectory _directory = directory;

    /// <summary>読み書きを直列化するロック。</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>最後に読み書きした内容。サーバーだけが書くので、再読み込みせずに使える。</summary>
    private ThreadBook? _cached;

    /// <inheritdoc/>
    public async Task<ThreadBook> LoadAsync(CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            return Read();
        } finally {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<TResult> UpdateAsync<TResult>(Func<ThreadBook, (ThreadBook Book, TResult Result)> update, CancellationToken cancellationToken) {
        await _gate.WaitAsync(cancellationToken);
        try {
            var (book, result) = update(Read());
            JsonFile.Write(_directory.GetFilePath(FileName), book, StoreJsonContext.Default.ThreadBook);
            _cached = book;
            return result;
        } finally {
            _gate.Release();
        }
    }

    /// <summary>スレッドを読む。ファイルがない、または壊れていれば空として扱う。</summary>
    /// <returns>すべてのスレッド。</returns>
    private ThreadBook Read() {
        return _cached ??= JsonFile.Read(_directory.GetFilePath(FileName), StoreJsonContext.Default.ThreadBook) ?? ThreadBook.Empty;
    }
}
