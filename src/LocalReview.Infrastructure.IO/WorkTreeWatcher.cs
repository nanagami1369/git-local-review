using LocalReview.Applications;

namespace LocalReview.Infrastructure.IO;

/// <summary><see cref="FileSystemWatcher"/> で作業ツリーのファイルの変更を監視する。</summary>
/// <param name="workTree">対象の作業ツリー。</param>
public sealed class WorkTreeWatcher(WorkTree workTree) : IWorkTreeWatcher {
    /// <summary>変更イベントを保持するバッファのサイズ。Windows で指定できる最大値。超えた分は取りこぼし、Error イベントになる。</summary>
    private const int BufferSize = 64 * 1024;

    /// <summary>対象の作業ツリー。</summary>
    private readonly WorkTree _workTree = workTree;

    /// <inheritdoc/>
    public IDisposable Start(Action<string?> onChanged) {
        var watcher = new FileSystemWatcher(_workTree.Root) {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = BufferSize,
        };
        watcher.Created += (_, args) => onChanged(ToRelativePath(args.FullPath));
        watcher.Changed += (_, args) => onChanged(ToRelativePath(args.FullPath));
        watcher.Deleted += (_, args) => onChanged(ToRelativePath(args.FullPath));
        watcher.Renamed += (_, args) => {
            onChanged(ToRelativePath(args.OldFullPath));
            onChanged(ToRelativePath(args.FullPath));
        };
        watcher.Error += (_, _) => onChanged(null);
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    /// <summary>絶対パスを、作業ツリーのルートからの相対パスに変換する。</summary>
    /// <param name="fullPath">絶対パス。</param>
    /// <returns>区切り文字を <c>/</c> にした相対パス。</returns>
    private string ToRelativePath(string fullPath) {
        return Path.GetRelativePath(_workTree.Root, fullPath).Replace('\\', '/');
    }
}
