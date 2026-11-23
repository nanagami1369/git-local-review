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

/// <summary>差分の取得を扱う。</summary>
/// <param name="repository">対象の git リポジトリ。</param>
/// <param name="rangeService">範囲セレクターの選択。</param>
/// <param name="timeProvider">TimeProvider。</param>
public sealed class DiffService(IGitRepository repository, RangeService rangeService, TimeProvider timeProvider) {
    /// <summary>ファイルを開くときに、直前に取得した変更の一覧を再利用してよい時間。</summary>
    public static readonly TimeSpan RecentChangesLifetime = TimeSpan.FromSeconds(10);

    /// <summary>TimeProvider。</summary>
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>直前に取得した変更の一覧と、取得した時刻。</summary>
    private (ChangeSet Changes, DateTimeOffset TakenAt)? _recent;

    /// <summary><see cref="_recent"/> のロック。</summary>
    private readonly Lock _recentGate = new();

    /// <summary>ファイル全体を表示する上限の行数。これを超えるファイルは変更箇所の周辺だけを表示する。</summary>
    public const int FullFileLineLimit = 20000;

    /// <summary>ファイル全体を取得するときに指定する前後の行数。ファイル全体が1つのハンクに収まるサイズにする。</summary>
    private const int FullContextLines = 1_000_000;

    /// <summary>大きいファイルで変更箇所の前後に含める行数。</summary>
    private const int PartialContextLines = 10;

    /// <summary>対象の git リポジトリ。</summary>
    private readonly IGitRepository _repository = repository;

    /// <summary>範囲セレクターの選択。</summary>
    private readonly RangeService _rangeService = rangeService;

    /// <summary>現在の範囲で変更されたファイルの一覧を取得する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>範囲と変更の一覧。</returns>
    public async Task<ChangeSet> GetChangesAsync(CancellationToken cancellationToken) {
        var range = await _rangeService.GetCurrentAsync(cancellationToken);
        var files = await _repository.ListChangesAsync(range.FromSha, range.ToSha, cancellationToken);
        var changes = new ChangeSet(range, files);
        lock (_recentGate) {
            _recent = (changes, _timeProvider.GetUtcNow());
        }
        return changes;
    }

    /// <summary>
    /// 直前に取得した変更の一覧を返す。<see cref="RecentChangesLifetime"/> を過ぎていれば再取得する。
    /// UI は一覧を取得した直後にファイルを開くので、git の呼び出しを1回分省ける。
    /// </summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>範囲と変更の一覧。</returns>
    private Task<ChangeSet> GetRecentChangesAsync(CancellationToken cancellationToken) {
        lock (_recentGate) {
            if (_recent is { } recent && _timeProvider.GetUtcNow() - recent.TakenAt < RecentChangesLifetime) {
                return Task.FromResult(recent.Changes);
            }
        }
        return GetChangesAsync(cancellationToken);
    }

    /// <summary>現在の範囲で1ファイルの差分をサイドバイサイドで取得する。</summary>
    /// <param name="path">対象ファイルの new 側のパス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サイドバイサイドの差分。</returns>
    /// <exception cref="ReviewException">指定したファイルが範囲内の変更に含まれないとき。</exception>
    public async Task<FileView> GetFileAsync(string path, CancellationToken cancellationToken) {
        var changes = await GetRecentChangesAsync(cancellationToken);
        var change = FindFile(changes, path);
        if (change is null) {
            // 直前の一覧の後にファイルが増えた場合に備えて、再取得してから判断する。
            changes = await GetChangesAsync(cancellationToken);
            change = FindFile(changes, path) ?? throw new ReviewException($"「{path}」はこの範囲の変更に含まれていません。");
        }
        if (change.IsBinary) {
            return new FileView(change, true, false, []);
        }

        var range = changes.Range;
        var isPartial = (change.Additions ?? 0) + (change.Deletions ?? 0) > FullFileLineLimit;
        var diff = await _repository.GetFileDiffAsync(
            range.FromSha, range.ToSha, change, isPartial ? PartialContextLines : FullContextLines, cancellationToken);
        var lineCount = diff.Hunks.Sum(hunk => hunk.Lines.Count);
        if (!isPartial && lineCount > FullFileLineLimit) {
            isPartial = true;
            diff = await _repository.GetFileDiffAsync(range.FromSha, range.ToSha, change, PartialContextLines, cancellationToken);
        }
        return new FileView(change, diff.IsBinary, isPartial, SideBySideBuilder.Build(diff));
    }

    /// <summary>変更の一覧からパスが一致するファイルを探す。</summary>
    /// <param name="changes">変更の一覧。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <returns>見つかったファイル。なければ <see langword="null"/>。</returns>
    private static FileChange? FindFile(ChangeSet changes, string path) {
        return changes.Files.SingleOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal));
    }
}
