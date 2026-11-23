using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>作業ツリーのルートを探す。</summary>
public interface IWorkTreeLocator {
    /// <summary>指定したフォルダーを含む作業ツリーのルートを探す。</summary>
    /// <param name="directory">探し始めるフォルダー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>作業ツリーのルートの絶対パス。git リポジトリの外なら <see langword="null"/>。</returns>
    Task<string?> FindRootAsync(string directory, CancellationToken cancellationToken);
}

/// <summary>レビュー対象の作業ツリーに対する git の操作。</summary>
public interface IGitRepository {
    /// <summary>リビジョン指定をコミットの SHA に解決する。</summary>
    /// <param name="revision">ブランチ名、タグ名、コミット SHA など。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの SHA。解決できなければ <see langword="null"/>。</returns>
    Task<string?> ResolveCommitAsync(string revision, CancellationToken cancellationToken);

    /// <summary>デフォルトブランチを探す。<c>origin/HEAD</c> の指す先、<c>main</c>、<c>master</c> の順に探す。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>デフォルトブランチのリビジョン指定。見つからなければ <see langword="null"/>。</returns>
    Task<string?> FindDefaultBranchAsync(CancellationToken cancellationToken);

    /// <summary>2つのコミットの merge-base を算出する。</summary>
    /// <param name="left">1つ目のリビジョン。</param>
    /// <param name="right">2つ目のリビジョン。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>merge-base の SHA。共通の祖先がなければ <see langword="null"/>。</returns>
    Task<string?> FindMergeBaseAsync(string left, string right, CancellationToken cancellationToken);

    /// <summary>HEAD のコミットと現在のブランチ名をまとめて取得する。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>HEAD の状態。コミットがまだなければ <see langword="null"/>。</returns>
    Task<HeadState?> GetHeadAsync(CancellationToken cancellationToken);

    /// <summary>Base の候補になるブランチを取得する。現在のブランチ自身は含めない。</summary>
    /// <param name="currentBranch">現在のブランチ名。detached HEAD なら <see langword="null"/>。</param>
    /// <param name="defaultBranch">デフォルトブランチ名。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>候補の一覧。並び順は問わない。</returns>
    Task<IReadOnlyList<BranchCandidate>> ListBranchCandidatesAsync(string? currentBranch, string? defaultBranch, CancellationToken cancellationToken);

    /// <summary>
    /// 現在の HEAD から merge-base まで、first-parent で辿ったコミット列を取得する。新しい順に並び、merge-base そのものは含めない。
    /// </summary>
    /// <param name="mergeBaseSha">merge-base のコミット SHA。</param>
    /// <param name="limit">取得する最大件数。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの一覧。</returns>
    Task<IReadOnlyList<LineCommit>> ListLineAsync(string mergeBaseSha, int limit, CancellationToken cancellationToken);

    /// <summary>1つのコミットの情報を取得する。</summary>
    /// <param name="sha">コミット SHA。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの情報。</returns>
    Task<LineCommit> GetCommitAsync(string sha, CancellationToken cancellationToken);

    /// <summary>範囲内で変更されたファイルの一覧を取得する。</summary>
    /// <param name="baseSha">base のコミット SHA。</param>
    /// <param name="headSha">head のコミット SHA。作業ツリーの状態なら <see langword="null"/>。このときは未追跡のファイルも含める。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>変更されたファイルの一覧。パスの順に並ぶ。</returns>
    Task<IReadOnlyList<FileChange>> ListChangesAsync(string baseSha, string? headSha, CancellationToken cancellationToken);

    /// <summary>1ファイルの差分を取得する。</summary>
    /// <param name="baseSha">base のコミット SHA。</param>
    /// <param name="headSha">head のコミット SHA。作業ツリーの状態なら <see langword="null"/>。</param>
    /// <param name="change">対象のファイル。<see cref="ListChangesAsync"/> が返したもの。</param>
    /// <param name="contextLines">変更箇所の前後に含める変更のない行の数。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ファイルの差分。</returns>
    Task<FileDiff> GetFileDiffAsync(string baseSha, string? headSha, FileChange change, int contextLines, CancellationToken cancellationToken);

    /// <summary>指定したパスのうち、.gitignore などで除外されているものを探す。追跡中のファイルは除外されていない扱いにする。</summary>
    /// <param name="paths">作業ツリーのルートからの相対パス。区切り文字は <c>/</c>。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>除外されているパス。</returns>
    /// <exception cref="ReviewException">判定できなかったとき。</exception>
    Task<IReadOnlySet<string>> FindIgnoredAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken);
}

/// <summary>作業ツリーのファイルの変更を監視する。</summary>
public interface IWorkTreeWatcher {
    /// <summary>監視を開始する。</summary>
    /// <param name="onChanged">
    /// 変更を受け取る処理。引数は作業ツリーのルートからの相対パスで、区切り文字は <c>/</c>。
    /// 変更イベントを取りこぼしてどこが変わったか分からないときは <see langword="null"/>。
    /// </param>
    /// <returns>破棄すると監視を終える。</returns>
    IDisposable Start(Action<string?> onChanged);
}

/// <summary>作業ツリーごとのレビューの状態を保存する。</summary>
public interface IReviewStateStore {
    /// <summary>ブランチごとに保存されている範囲セレクターの選択を読み込む。</summary>
    /// <param name="branchKey">Compare のブランチ名。detached HEAD は <see cref="RangeService.DetachedBranchKey"/>。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存されている選択。保存されていなければ <see langword="null"/>。</returns>
    Task<ReviewSelection?> LoadSelectionAsync(string branchKey, CancellationToken cancellationToken);

    /// <summary>ブランチごとに範囲セレクターの選択を保存する。</summary>
    /// <param name="branchKey">Compare のブランチ名。detached HEAD は <see cref="RangeService.DetachedBranchKey"/>。</param>
    /// <param name="selection">保存する選択。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存の完了を表すタスク。</returns>
    Task SaveSelectionAsync(string branchKey, ReviewSelection selection, CancellationToken cancellationToken);

    /// <summary>ステータスの記録をすべて読み込む。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>記録の一覧。</returns>
    Task<IReadOnlyList<ReviewMark>> LoadMarksAsync(CancellationToken cancellationToken);

    /// <summary>ステータスを記録する。同じパスと内容の記録があれば置き換える。<see cref="ReviewStatus.Unreviewed"/> は記録を消す。</summary>
    /// <param name="mark">記録するステータス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存の完了を表すタスク。</returns>
    Task SaveMarkAsync(ReviewMark mark, CancellationToken cancellationToken);

    /// <summary>UI で最後に開いたファイルのパスを読み込む。サーバーの再起動後に同じファイルから再開するために使う。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ファイルのパス。記録がなければ <see langword="null"/>。</returns>
    Task<string?> LoadLastFileAsync(CancellationToken cancellationToken);

    /// <summary>UI で最後に開いたファイルのパスを記録する。</summary>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存の完了を表すタスク。</returns>
    Task SaveLastFileAsync(string path, CancellationToken cancellationToken);
}

/// <summary>実行中のサーバーの情報。</summary>
/// <param name="ProcessId">サーバーのプロセス ID。</param>
/// <param name="Port">リッスンしているポート番号。</param>
/// <param name="Token">リクエストに添える認証トークン。</param>
/// <param name="WorkTreeRoot">対象の作業ツリーのルート。</param>
public sealed record InstanceInfo(int ProcessId, int Port, string Token, string WorkTreeRoot) {
    /// <summary>サーバーの基準 URL。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string BaseUrl => $"http://127.0.0.1:{Port}";
}

/// <summary>作業ツリーごとのサーバーの登録情報を管理する。</summary>
public interface IInstanceRegistry {
    /// <summary>このサーバーが唯一のインスタンスであることを取得する。</summary>
    /// <returns>取得できたら、解放用の <see cref="IDisposable"/>。他のサーバーがすでに取得していれば <see langword="null"/>。</returns>
    IDisposable? TryAcquireServerLock();

    /// <summary>登録されているサーバーの情報を読む。</summary>
    /// <returns>サーバーの情報。登録されていなければ <see langword="null"/>。</returns>
    InstanceInfo? Read();

    /// <summary>サーバーの情報を登録する。</summary>
    /// <param name="info">登録する情報。</param>
    void Write(InstanceInfo info);

    /// <summary>サーバーの登録を消す。</summary>
    void Delete();
}

/// <summary>このプロセスが扱う作業ツリー。</summary>
/// <param name="Root">作業ツリーのルートの絶対パス。</param>
public sealed record WorkTree(string Root) {
    /// <summary>インスタンスを識別するキー。</summary>
    public string Key { get; } = InstanceKey.FromWorkTreeRoot(Root);

    /// <summary>UI に出す名前。ルートのフォルダー名。</summary>
    public string Name => Path.GetFileName(Root.TrimEnd('/', '\\'));
}

/// <summary>ユーザーに表示するエラー。メッセージはそのまま UI やコンソールに出す。</summary>
/// <param name="message">ユーザーに表示するメッセージ。</param>
public sealed class ReviewException(string message) : Exception(message);

/// <summary>HEAD の状態。</summary>
/// <param name="Sha">HEAD のコミット SHA。</param>
/// <param name="Branch">現在のブランチ名。detached HEAD なら <see langword="null"/>。</param>
public sealed record HeadState(string Sha, string? Branch);

/// <summary>スレッドを保存する。</summary>
public interface IThreadStore {
    /// <summary>すべてのスレッドを読み込む。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>すべてのスレッド。</returns>
    Task<ThreadBook> LoadAsync(CancellationToken cancellationToken);

    /// <summary>スレッドを読み込み、更新して保存する。読み込みから保存までの間、ほかの更新は待たせる。</summary>
    /// <typeparam name="TResult">更新の結果の型。</typeparam>
    /// <param name="update">今のスレッドから、保存するスレッドと結果を作る処理。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>更新の結果。</returns>
    Task<TResult> UpdateAsync<TResult>(Func<ThreadBook, (ThreadBook Book, TResult Result)> update, CancellationToken cancellationToken);
}

/// <summary>UI に変更を通知する。</summary>
public interface IReviewNotifier {
    /// <summary>スレッドが変わったことを通知する。</summary>
    /// <param name="path">変わったスレッドのファイルのパス。</param>
    void ThreadsChanged(string path);

    /// <summary>lr wait の待機状態が変わったことを通知する。</summary>
    /// <param name="isWaiting">待機中なら <see langword="true"/>。</param>
    void AgentWaitingChanged(bool isWaiting);

    /// <summary>作業ツリーやブランチが変わり、差分が変わった可能性があることを通知する。</summary>
    void WorkTreeChanged();
}

/// <summary>指定したスレッドが存在しない。</summary>
/// <param name="threadId">指定されたスレッドの ID。</param>
public sealed class ThreadNotFoundException(string threadId) : Exception($"スレッド {threadId} は存在しません。") {
    /// <summary>指定されたスレッドの ID。</summary>
    public string ThreadId { get; } = threadId;
}
