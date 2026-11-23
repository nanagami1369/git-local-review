using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>範囲内の変更の一覧。</summary>
/// <param name="Range">解決済みの範囲。</param>
/// <param name="Files">変更されたファイル。</param>
public sealed record ChangeSet(ResolvedRange Range, IReadOnlyList<FileChange> Files);

/// <summary>サイドバイサイドの1ファイルの差分。</summary>
/// <param name="Change">対象のファイル。</param>
/// <param name="IsBinary">バイナリファイルなら <see langword="true"/>。</param>
/// <param name="IsPartial">ファイルが大きいため変更箇所の周辺だけを含むなら <see langword="true"/>。</param>
/// <param name="Rows">サイドバイサイドの行。</param>
public sealed record FileView(FileChange Change, bool IsBinary, bool IsPartial, IReadOnlyList<SideBySideRow> Rows);

/// <summary>PR の差分の取得を扱う。</summary>
/// <param name="gitFactory">git の操作を作るファクトリー。</param>
/// <param name="rangeService">範囲セレクターの選択。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class DiffService(IGitRepositoryFactory gitFactory, RangeService rangeService, TimeProvider timeProvider) {
    /// <summary>ファイルを開くときに、直前に取得した変更の一覧を再利用してよい時間。</summary>
    public static readonly TimeSpan RecentChangesLifetime = TimeSpan.FromSeconds(10);

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>PR ごとの、直前に取得した変更の一覧と、取得した時刻。</summary>
    private readonly Dictionary<string, (ChangeSet Changes, DateTimeOffset TakenAt)> _recent = new(StringComparer.Ordinal);

    /// <summary><see cref="_recent"/> のロック。</summary>
    private readonly Lock _recentGate = new();

    /// <summary>ファイル全体を表示する上限の行数。これを超えるファイルは変更箇所の周辺だけを表示する。</summary>
    public const int FullFileLineLimit = 20000;

    /// <summary>ファイル全体を取得するときに指定する前後の行数。ファイル全体が1つのハンクに収まるサイズにする。</summary>
    private const int FullContextLines = 1_000_000;

    /// <summary>大きいファイルで変更箇所の前後に含める行数。</summary>
    private const int PartialContextLines = 10;

    /// <summary>git の操作を作るファクトリー。</summary>
    private readonly IGitRepositoryFactory _gitFactory = gitFactory;

    /// <summary>範囲セレクターの選択。</summary>
    private readonly RangeService _rangeService = rangeService;

    /// <summary>PR の今の範囲で変更されたファイルの一覧を取得する。</summary>
    /// <param name="pull">PR。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>範囲と変更の一覧。</returns>
    public async Task<ChangeSet> GetChangesAsync(PullRequest pull, CancellationToken cancellationToken) {
        var changes = await ListChangesAsync(await _rangeService.GetCurrentAsync(pull, cancellationToken), cancellationToken);
        lock (_recentGate) {
            _recent[pull.Id] = (changes, _timeProvider.GetUtcNow());
        }
        return changes;
    }

    /// <summary>PR のデフォルトの範囲（分岐点 → 最新）で変更されたファイルの一覧を取得する。Claude に渡すスレッドの判定に使う。</summary>
    /// <param name="pull">PR。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>範囲と変更の一覧。</returns>
    public async Task<ChangeSet> GetDefaultChangesAsync(PullRequest pull, CancellationToken cancellationToken) {
        return await ListChangesAsync(await _rangeService.GetDefaultAsync(pull, cancellationToken), cancellationToken);
    }

    /// <summary>範囲で変更されたファイルの一覧を取得する。</summary>
    /// <param name="range">解決済みの範囲。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>範囲と変更の一覧。</returns>
    private async Task<ChangeSet> ListChangesAsync(ResolvedRange range, CancellationToken cancellationToken) {
        var files = await _gitFactory.Open(range.GitDirectory).ListChangesAsync(range.FromSha, range.ToSha, cancellationToken);
        return new ChangeSet(range, files);
    }

    /// <summary>
    /// PR について直前に取得した変更の一覧を返す。<see cref="RecentChangesLifetime"/> を過ぎていれば再取得する。
    /// UI は一覧を取得した直後にファイルを開くので、git の呼び出しを1回分省ける。
    /// </summary>
    /// <param name="pull">PR。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>範囲と変更の一覧。</returns>
    private Task<ChangeSet> GetRecentChangesAsync(PullRequest pull, CancellationToken cancellationToken) {
        lock (_recentGate) {
            if (_recent.TryGetValue(pull.Id, out var recent) && _timeProvider.GetUtcNow() - recent.TakenAt < RecentChangesLifetime) {
                return Task.FromResult(recent.Changes);
            }
        }
        return GetChangesAsync(pull, cancellationToken);
    }

    /// <summary>PR の今の範囲で1ファイルの差分をサイドバイサイドで取得する。</summary>
    /// <param name="pull">PR。</param>
    /// <param name="path">対象ファイルの new 側のパス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サイドバイサイドの差分。</returns>
    /// <exception cref="ReviewException">指定したファイルが範囲内の変更に含まれないとき。</exception>
    public async Task<FileView> GetFileAsync(PullRequest pull, string path, CancellationToken cancellationToken) {
        var changes = await GetRecentChangesAsync(pull, cancellationToken);
        if (FindFile(changes, path) is null) {
            // 直前の一覧の後にファイルが増えた場合に備えて、再取得してから判断する。
            changes = await GetChangesAsync(pull, cancellationToken);
        }
        return await GetFileAsync(changes, path, cancellationToken);
    }

    /// <summary>変更の一覧の範囲で1ファイルの差分をサイドバイサイドで取得する。</summary>
    /// <param name="changes">変更の一覧。</param>
    /// <param name="path">対象ファイルの new 側のパス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サイドバイサイドの差分。</returns>
    /// <exception cref="ReviewException">指定したファイルが範囲内の変更に含まれないとき。</exception>
    public async Task<FileView> GetFileAsync(ChangeSet changes, string path, CancellationToken cancellationToken) {
        var change = FindFile(changes, path) ?? throw new ReviewException($"「{path}」はこの範囲の変更に含まれていません。");
        if (change.IsBinary) {
            return new FileView(change, true, false, []);
        }

        var range = changes.Range;
        var git = _gitFactory.Open(range.GitDirectory);
        var isPartial = (change.Additions ?? 0) + (change.Deletions ?? 0) > FullFileLineLimit;
        var diff = await git.GetFileDiffAsync(
            range.FromSha, range.ToSha, change, isPartial ? PartialContextLines : FullContextLines, cancellationToken);
        var lineCount = diff.Hunks.Sum(hunk => hunk.Lines.Count);
        if (!isPartial && lineCount > FullFileLineLimit) {
            isPartial = true;
            diff = await git.GetFileDiffAsync(range.FromSha, range.ToSha, change, PartialContextLines, cancellationToken);
        }
        return new FileView(change, diff.IsBinary, isPartial, SideBySideBuilder.Build(diff));
    }

    /// <summary>変更の一覧からパスが一致するファイルを探す。</summary>
    /// <param name="changes">変更の一覧。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <returns>見つかったファイル。なければ <see langword="null"/>。</returns>
    public static FileChange? FindFile(ChangeSet changes, string path) {
        return changes.Files.SingleOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal));
    }
}
