using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>範囲内の変更の一覧。</summary>
/// <param name="Range">解決済みの範囲。</param>
/// <param name="Files">変更されたファイル。</param>
public sealed record ChangeSet(ResolvedRange Range, IReadOnlyList<FileChange> Files);

/// <summary>1ファイルの差分を、どこまで読み込むか。</summary>
public enum FileLoad {
    /// <summary>描く行数が上限に収まる範囲で決める。ファイル全体が収まれば全体、差分だけが収まれば差分、差分も収まらなければ行を返さない。</summary>
    Auto,

    /// <summary>行数にかかわらず、差分を返す。</summary>
    Diff,

    /// <summary>行数にかかわらず、ファイル全体を返す。</summary>
    Whole,
}

/// <summary>サイドバイサイドの1ファイルの差分。</summary>
/// <param name="Change">対象のファイル。</param>
/// <param name="IsBinary">バイナリファイルなら <see langword="true"/>。</param>
/// <param name="IsWhole">行がファイル全体を含むなら <see langword="true"/>。差分だけなら <see langword="false"/>。</param>
/// <param name="IsDeferred">描く行数が上限を超えるため、行を返していないなら <see langword="true"/>。</param>
/// <param name="LineCount">差分の行数。行を返していないときも、返したら描くことになる行数を持つ。</param>
/// <param name="Rows">サイドバイサイドの行。</param>
public sealed record FileView(FileChange Change, bool IsBinary, bool IsWhole, bool IsDeferred, int LineCount, IReadOnlyList<SideBySideRow> Rows);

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

    /// <summary>
    /// 読み込み方を指定しないときに、一度に描く行数の上限。
    /// 5,000 行で描くのに 0.5 秒前後、10,000 行で 1.5 秒前後かかったことから、待たされる感じが出ない値にした。
    /// </summary>
    public const int DrawLineLimit = 5000;

    /// <summary>ファイル全体を取得するときに指定する前後の行数。ファイル全体が1つのハンクに収まるサイズにする。</summary>
    private const int WholeContextLines = 1_000_000;

    /// <summary>差分だけを取得するときに、変更箇所の前後に含める行数。</summary>
    private const int DiffContextLines = 10;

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
    /// <param name="load">どこまで読み込むか。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サイドバイサイドの差分。</returns>
    /// <exception cref="ReviewException">指定したファイルが範囲内の変更に含まれないとき。</exception>
    public async Task<FileView> GetFileAsync(PullRequest pull, string path, FileLoad load, CancellationToken cancellationToken) {
        var changes = await GetRecentChangesAsync(pull, cancellationToken);
        if (FindFile(changes, path) is null) {
            // 直前の一覧の後にファイルが増えた場合に備えて、再取得してから判断する。
            changes = await GetChangesAsync(pull, cancellationToken);
        }
        return await GetFileAsync(changes, path, load, cancellationToken);
    }

    /// <summary>変更の一覧の範囲で1ファイルの差分をサイドバイサイドで取得する。</summary>
    /// <param name="changes">変更の一覧。</param>
    /// <param name="path">対象ファイルの new 側のパス。</param>
    /// <param name="load">どこまで読み込むか。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>サイドバイサイドの差分。</returns>
    /// <exception cref="ReviewException">指定したファイルが範囲内の変更に含まれないとき。</exception>
    private async Task<FileView> GetFileAsync(ChangeSet changes, string path, FileLoad load, CancellationToken cancellationToken) {
        var change = FindFile(changes, path) ?? throw new ReviewException($"「{path}」はこの範囲の変更に含まれていません。");
        if (change.IsBinary) {
            return new FileView(change, true, false, false, 0, []);
        }

        var range = changes.Range;
        var git = _gitFactory.Open(range.GitDirectory);
        // 追加と削除は、差分がファイル全体になる。
        var diffIsWhole = change.Kind is FileChangeKind.Added or FileChangeKind.Deleted;

        // 全体を描いても上限に収まりそうなら、全体を取得してみる。変更行数だけで上限を超えるなら、全体は収まらないので取得しない。
        var mayFitWhole = (change.Additions ?? 0) + (change.Deletions ?? 0) <= DrawLineLimit;
        if (load == FileLoad.Whole || (load == FileLoad.Auto && mayFitWhole && !diffIsWhole)) {
            var whole = await git.GetFileDiffAsync(range.FromSha, range.ToSha, change, WholeContextLines, cancellationToken);
            var wholeLineCount = CountLines(whole);
            if (load == FileLoad.Whole || wholeLineCount <= DrawLineLimit) {
                return new FileView(change, whole.IsBinary, true, false, wholeLineCount, SideBySideBuilder.Build(whole));
            }
        }

        var diff = await git.GetFileDiffAsync(range.FromSha, range.ToSha, change, DiffContextLines, cancellationToken);
        var lineCount = CountLines(diff);
        if (load == FileLoad.Auto && lineCount > DrawLineLimit) {
            return new FileView(change, diff.IsBinary, diffIsWhole, true, lineCount, []);
        }
        return new FileView(change, diff.IsBinary, diffIsWhole, false, lineCount, SideBySideBuilder.Build(diff, DiffContextLines));
    }

    /// <summary>差分の行数を数える。</summary>
    /// <param name="diff">1ファイルの差分。</param>
    /// <returns>ハンクに含まれる行の数。</returns>
    private static int CountLines(FileDiff diff) {
        return diff.Hunks.Sum(hunk => hunk.Lines.Count);
    }

    /// <summary>変更の一覧からパスが一致するファイルを探す。</summary>
    /// <param name="changes">変更の一覧。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <returns>見つかったファイル。なければ <see langword="null"/>。</returns>
    public static FileChange? FindFile(ChangeSet changes, string path) {
        return changes.Files.SingleOrDefault(file => string.Equals(file.Path, path, StringComparison.Ordinal));
    }
}
