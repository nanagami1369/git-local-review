using LocalReview.Applications;

namespace LocalReview.Infrastructure.IO;

/// <summary><see cref="FileSystemWatcher"/> でフォルダーの中のファイルの変更を監視する。</summary>
public sealed class DirectoryWatcher : IDirectoryWatcher {
    /// <summary>変更イベントを保持するバッファのサイズ。Windows で指定できる最大値。超えた分は取りこぼし、Error イベントになる。</summary>
    private const int BufferSize = 64 * 1024;

    /// <inheritdoc/>
    public IDisposable Start(string root, Action<string?> onChanged) {
        var watcher = new FileSystemWatcher(root) {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = BufferSize,
        };
        watcher.Created += (_, args) => onChanged(ToRelativePath(root, args.FullPath));
        watcher.Changed += (_, args) => onChanged(ToRelativePath(root, args.FullPath));
        watcher.Deleted += (_, args) => onChanged(ToRelativePath(root, args.FullPath));
        watcher.Renamed += (_, args) => {
            onChanged(ToRelativePath(root, args.OldFullPath));
            onChanged(ToRelativePath(root, args.FullPath));
        };
        watcher.Error += (_, _) => onChanged(null);
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    /// <summary>絶対パスを、監視するフォルダーからの相対パスに変換する。</summary>
    /// <param name="root">監視するフォルダー。</param>
    /// <param name="fullPath">絶対パス。</param>
    /// <returns>区切り文字を <c>/</c> にした相対パス。</returns>
    private static string ToRelativePath(string root, string fullPath) {
        return Path.GetRelativePath(root, fullPath).Replace('\\', '/');
    }
}
