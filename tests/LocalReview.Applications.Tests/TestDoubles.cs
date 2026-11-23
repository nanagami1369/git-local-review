using LocalReview.Models;

namespace LocalReview.Applications.Tests;

/// <summary>一覧をメモリーに持つストア。</summary>
internal sealed class MemoryBookStore<TBook>(TBook book) : IBookStore<TBook> {
    public TBook Book { get; set; } = book;

    public Task<TBook> LoadAsync(CancellationToken cancellationToken) {
        return Task.FromResult(Book);
    }

    public Task<TResult> UpdateAsync<TResult>(Func<TBook, (TBook Book, TResult Result)> update, CancellationToken cancellationToken) {
        var (book, result) = update(Book);
        Book = book;
        return Task.FromResult(result);
    }
}

/// <summary>通知を記録する。</summary>
internal sealed class RecordingNotifier : IReviewNotifier {
    public List<string> ChangedPulls { get; } = [];

    public List<IReadOnlyList<string>> WaitingChanges { get; } = [];

    public void PullChanged(string pullId) {
        ChangedPulls.Add(pullId);
    }

    public void ThreadsChanged(string pullId, string path) {
    }

    public void AgentWaitingChanged(IReadOnlyList<string> repositoryKeys) {
        WaitingChanges.Add(repositoryKeys);
    }

    public void DiffChanged(string pullId) {
    }
}

/// <summary>
/// 次の履歴を持つリポジトリ。my-branch は main から M1 で分岐し、C1 → C2 → C3 と進んでいる。dep は C1 を指す。
/// <code>
/// main:       M0──M1──M2
///                  \
/// my-branch:        C1──C2──C3
/// </code>
/// </summary>
internal sealed class SampleRepository : IRepositoryLocator, IGitRepositoryFactory, IGitRepository {
    public const string CommonDirectory = @"C:\repo\.git";

    public const string WorkTreeRoot = @"C:\repo";

    /// <summary>Head から first-parent で辿った履歴。rebase を表すときは差し替える。</summary>
    public List<string> History { get; set; } = ["C3", "C2", "C1", "M1", "M0"];

    /// <summary>リポジトリにあるコミット。gc されたコミットを表すときは含めない。</summary>
    public HashSet<string> Commits { get; } = new(["C3", "C2", "C1", "M2", "M1", "M0"], StringComparer.Ordinal);

    public Dictionary<string, string> Refs { get; } = new(StringComparer.Ordinal) {
        ["refs/heads/my-branch"] = "C3",
        ["refs/heads/main"] = "M2",
        ["refs/heads/dep"] = "C1",
        ["refs/remotes/origin/main"] = "M2",
    };

    /// <summary>作業ツリーの一覧。<see langword="null"/> ならリポジトリが見つからない。</summary>
    public List<WorkTreeEntry>? WorkTrees { get; set; } = [new WorkTreeEntry(WorkTreeRoot, "my-branch")];

    /// <summary>カレントフォルダーでチェックアウトしているブランチ。</summary>
    public string? CurrentBranch { get; set; } = "my-branch";

    /// <summary><see cref="Open"/> に渡されたフォルダー。</summary>
    public List<string> OpenedDirectories { get; } = [];

    public Task<RepositoryLocation?> LocateAsync(string directory, CancellationToken cancellationToken) {
        return Task.FromResult<RepositoryLocation?>(directory.StartsWith(WorkTreeRoot, StringComparison.Ordinal)
            ? new RepositoryLocation(CommonDirectory, WorkTreeRoot, CurrentBranch)
            : null);
    }

    public Task<IReadOnlyList<WorkTreeEntry>?> ListWorkTreesAsync(string commonDirectory, CancellationToken cancellationToken) {
        return Task.FromResult<IReadOnlyList<WorkTreeEntry>?>(WorkTrees);
    }

    public IGitRepository Open(string directory) {
        OpenedDirectories.Add(directory);
        return this;
    }

    public Task<string?> ResolveCommitAsync(string revision, CancellationToken cancellationToken) {
        return Task.FromResult(Refs.GetValueOrDefault(revision) ?? (Commits.Contains(revision) ? revision : null));
    }

    public Task<string?> FindMergeBaseAsync(string left, string right, CancellationToken cancellationToken) {
        return Task.FromResult<string?>(right switch {
            "M2" => "M1",
            "C1" => "C1",
            _ => null,
        });
    }

    public Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken) {
        return Task.FromResult(History.SkipWhile(sha => sha != descendant).Contains(ancestor));
    }

    public Task<IReadOnlyList<LineCommit>> ListLineAsync(string mergeBaseSha, string headSha, int limit, CancellationToken cancellationToken) {
        var commits = History.SkipWhile(sha => sha != headSha).TakeWhile(sha => sha != mergeBaseSha).Take(limit).Select(Commit).ToList();
        return Task.FromResult<IReadOnlyList<LineCommit>>(commits);
    }

    public Task<LineCommit> GetCommitAsync(string sha, CancellationToken cancellationToken) {
        return Task.FromResult(Commit(sha));
    }

    public Task<IReadOnlyList<FileChange>> ListChangesAsync(string baseSha, string? headSha, CancellationToken cancellationToken) {
        return Task.FromResult<IReadOnlyList<FileChange>>([]);
    }

    public Task<FileDiff> GetFileDiffAsync(string baseSha, string? headSha, FileChange change, int contextLines, CancellationToken cancellationToken) {
        return Task.FromResult(FileDiff.Empty);
    }

    public Task<IReadOnlySet<string>> FindIgnoredAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken) {
        return Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));
    }

    private static LineCommit Commit(string sha) {
        return new LineCommit(sha, sha, $"commit {sha}", []);
    }
}

/// <summary>固定した時刻を返す時間の取得元。</summary>
internal sealed class FixedTimeProvider : TimeProvider {
    public static readonly DateTimeOffset Now = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() {
        return Now;
    }
}

/// <summary>テストで使うサービスの組み立て。</summary>
internal static class TestServices {
    /// <summary>メモリー上のストアで PR サービスを作る。</summary>
    public static PullService CreatePullService(MemoryBookStore<PullBook> store, SampleRepository repository, RecordingNotifier notifier) {
        var inbox = new AgentInbox(new MemoryBookStore<ThreadBook>(ThreadBook.Empty), store, notifier, new FixedTimeProvider());
        return new PullService(store, repository, repository, inbox, notifier, new FixedTimeProvider());
    }
}
