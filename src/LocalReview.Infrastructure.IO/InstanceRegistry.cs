using LocalReview.Applications;

namespace LocalReview.Infrastructure.IO;

/// <summary>
/// サーバーの登録情報をファイルで管理する。
/// 唯一のインスタンスであることは、ロックファイルを共有なしで開き続けることで保証する。プロセスが終われば OS が自動で解放する。
/// </summary>
/// <param name="directory">ステートファイルを置くフォルダー。</param>
public sealed class InstanceRegistry(InstanceDirectory directory) : IInstanceRegistry {
    /// <summary>サーバーの情報を書くファイル名。</summary>
    private const string InstanceFileName = "instance.json";

    /// <summary>ロックファイルの名前。</summary>
    private const string LockFileName = "server.lock";

    /// <summary>ステートファイルを置くフォルダー。</summary>
    private readonly InstanceDirectory _directory = directory;

    /// <inheritdoc/>
    public IDisposable? TryAcquireServerLock() {
        try {
            return new FileStream(_directory.GetFilePath(LockFileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        } catch (IOException) {
            return null;
        }
    }

    /// <inheritdoc/>
    public InstanceInfo? Read() {
        return JsonFile.Read(_directory.GetFilePath(InstanceFileName), StoreJsonContext.Default.InstanceInfo);
    }

    /// <inheritdoc/>
    public void Write(InstanceInfo info) {
        JsonFile.Write(_directory.GetFilePath(InstanceFileName), info, StoreJsonContext.Default.InstanceInfo);
    }

    /// <inheritdoc/>
    public void Delete() {
        File.Delete(_directory.GetFilePath(InstanceFileName));
    }
}
