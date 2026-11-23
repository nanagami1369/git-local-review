using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>フォルダーを含むリポジトリの場所。</summary>
/// <param name="CommonDirectory">リポジトリの共通フォルダー（<c>git rev-parse --git-common-dir</c>）の絶対パス。</param>
/// <param name="WorkTreeRoot">フォルダーを含む作業ツリーのルートの絶対パス。</param>
/// <param name="CurrentBranch">その作業ツリーでチェックアウトしているブランチ名。detached HEAD なら <see langword="null"/>。</param>
public sealed record RepositoryLocation(string CommonDirectory, string WorkTreeRoot, string? CurrentBranch) {
    /// <summary>リポジトリを識別するキー。</summary>
    public string Key { get; } = RepositoryKey.FromCommonDirectory(CommonDirectory);
}

/// <summary>リポジトリの作業ツリー。</summary>
/// <param name="Root">作業ツリーのルートの絶対パス。</param>
/// <param name="Branch">チェックアウトしているブランチ名（<c>refs/heads/</c> を除いたもの）。detached HEAD なら <see langword="null"/>。</param>
public sealed record WorkTreeEntry(string Root, string? Branch);

/// <summary>リポジトリと作業ツリーを探す。</summary>
public interface IRepositoryLocator {
    /// <summary>指定したフォルダーを含むリポジトリを探す。</summary>
    /// <param name="directory">探し始めるフォルダー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>リポジトリの場所。git リポジトリの外なら <see langword="null"/>。</returns>
    Task<RepositoryLocation?> LocateAsync(string directory, CancellationToken cancellationToken);

    /// <summary>リポジトリの作業ツリーを列挙する。</summary>
    /// <param name="commonDirectory">リポジトリの共通フォルダー。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>作業ツリーの一覧。リポジトリが見つからなければ <see langword="null"/>。</returns>
    Task<IReadOnlyList<WorkTreeEntry>?> ListWorkTreesAsync(string commonDirectory, CancellationToken cancellationToken);
}

/// <summary><see cref="IGitRepository"/> を作る。</summary>
public interface IGitRepositoryFactory {
    /// <summary>指定したフォルダーで git を実行するリポジトリを作る。</summary>
    /// <param name="directory">
    /// git を実行するフォルダー。作業ツリーのルートなら作業中の変更も扱える。共通フォルダーならコミット同士の操作だけを扱える。
    /// </param>
    /// <returns>リポジトリ。</returns>
    IGitRepository Open(string directory);
}

/// <summary>1つのフォルダーで実行する git の操作。</summary>
public interface IGitRepository {
    /// <summary>リビジョン指定をコミットの SHA に解決する。</summary>
    /// <param name="revision">完全な参照名、コミット SHA など。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの SHA。解決できなければ <see langword="null"/>。</returns>
    Task<string?> ResolveCommitAsync(string revision, CancellationToken cancellationToken);

    /// <summary>2つのコミットの merge-base を算出する。</summary>
    /// <param name="left">1つ目のリビジョン。</param>
    /// <param name="right">2つ目のリビジョン。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>merge-base の SHA。共通の祖先がなければ <see langword="null"/>。</returns>
    Task<string?> FindMergeBaseAsync(string left, string right, CancellationToken cancellationToken);

    /// <summary>1つ目のコミットが2つ目のコミットの祖先（または同じコミット）か判定する。</summary>
    /// <param name="ancestor">祖先かどうかを調べるコミット SHA。</param>
    /// <param name="descendant">子孫の側のコミット SHA。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>祖先なら <see langword="true"/>。</returns>
    Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken);

    /// <summary>
    /// Head のコミットから merge-base まで、first-parent で辿ったコミット列を取得する。新しい順に並び、merge-base そのものは含めない。
    /// </summary>
    /// <param name="mergeBaseSha">merge-base のコミット SHA。</param>
    /// <param name="headSha">Head のコミット SHA。</param>
    /// <param name="limit">取得する最大件数。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>コミットの一覧。</returns>
    Task<IReadOnlyList<LineCommit>> ListLineAsync(string mergeBaseSha, string headSha, int limit, CancellationToken cancellationToken);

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

/// <summary>フォルダーの中のファイルの変更を監視する。</summary>
public interface IDirectoryWatcher {
    /// <summary>監視を開始する。</summary>
    /// <param name="root">監視するフォルダー。配下のフォルダーも含める。</param>
    /// <param name="onChanged">
    /// 変更を受け取る処理。引数は <paramref name="root"/> からの相対パスで、区切り文字は <c>/</c>。
    /// 変更イベントを取りこぼしてどこが変わったか分からないときは <see langword="null"/>。
    /// </param>
    /// <returns>破棄すると監視を終える。</returns>
    IDisposable Start(string root, Action<string?> onChanged);
}

/// <summary>PR ごとのレビューの状態（ファイルのステータス、最後に開いたファイル）を保存する。</summary>
public interface IReviewStateStore {
    /// <summary>PR のステータスの記録をすべて読み込む。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>記録の一覧。</returns>
    Task<IReadOnlyList<ReviewMark>> LoadMarksAsync(string pullId, CancellationToken cancellationToken);

    /// <summary>ステータスを記録する。同じパスと内容の記録があれば置き換える。<see cref="ReviewStatus.Unreviewed"/> は記録を消す。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="mark">記録するステータス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存の完了を表すタスク。</returns>
    Task SaveMarkAsync(string pullId, ReviewMark mark, CancellationToken cancellationToken);

    /// <summary>UI で最後に開いたファイルのパスを読み込む。サーバーの再起動後に同じファイルから再開するために使う。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>ファイルのパス。記録がなければ <see langword="null"/>。</returns>
    Task<string?> LoadLastFileAsync(string pullId, CancellationToken cancellationToken);

    /// <summary>UI で最後に開いたファイルのパスを記録する。</summary>
    /// <param name="pullId">PR の ID。</param>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>保存の完了を表すタスク。</returns>
    Task SaveLastFileAsync(string pullId, string path, CancellationToken cancellationToken);
}

/// <summary>1つのファイルにまとめて保存する一覧（<see cref="PullBook"/>、<see cref="ThreadBook"/>）のストア。</summary>
/// <typeparam name="TBook">一覧の型。</typeparam>
public interface IBookStore<TBook> {
    /// <summary>一覧を読み込む。</summary>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>一覧。</returns>
    Task<TBook> LoadAsync(CancellationToken cancellationToken);

    /// <summary>一覧を読み込み、更新して保存する。読み込みから保存までの間、ほかの更新は待たせる。</summary>
    /// <typeparam name="TResult">更新の結果の型。</typeparam>
    /// <param name="update">今の一覧から、保存する一覧と結果を作る処理。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    /// <returns>更新の結果。</returns>
    Task<TResult> UpdateAsync<TResult>(Func<TBook, (TBook Book, TResult Result)> update, CancellationToken cancellationToken);
}

/// <summary>実行中のサーバーの情報。</summary>
/// <param name="ProcessId">サーバーのプロセス ID。</param>
/// <param name="Port">リッスンしているポート番号。</param>
/// <param name="Token">リクエストに添える認証トークン。</param>
public sealed record InstanceInfo(int ProcessId, int Port, string Token) {
    /// <summary>サーバーの基準 URL。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string BaseUrl => $"http://127.0.0.1:{Port}";
}

/// <summary>サーバーの登録情報を管理する。</summary>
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

/// <summary>ユーザーに表示するエラー。メッセージはそのまま UI やコンソールに出す。</summary>
/// <param name="message">ユーザーに表示するメッセージ。</param>
public class ReviewException(string message) : Exception(message);

/// <summary>UI に変更を通知する。</summary>
public interface IReviewNotifier {
    /// <summary>PR が起票・更新されたことを通知する。</summary>
    /// <param name="pullId">起票・更新した PR の ID。</param>
    void PullChanged(string pullId);

    /// <summary>スレッドが変わったことを通知する。</summary>
    /// <param name="pullId">スレッドの PR の ID。</param>
    /// <param name="path">変わったスレッドのファイルのパス。</param>
    void ThreadsChanged(string pullId, string path);

    /// <summary>lr wait の待機状態が変わったことを通知する。</summary>
    /// <param name="repositoryKeys">lr wait が待ち受けているリポジトリのキー。待ち受けている lr wait がなければ空。</param>
    void AgentWaitingChanged(IReadOnlyList<string> repositoryKeys);

    /// <summary>作業ツリーやブランチが変わり、PR の差分が変わった可能性があることを通知する。</summary>
    /// <param name="pullId">差分が変わった可能性のある PR の ID。</param>
    void DiffChanged(string pullId);
}

/// <summary>指定したスレッドが存在しない。</summary>
/// <param name="threadId">指定されたスレッドの ID。</param>
public sealed class ThreadNotFoundException(string threadId) : ReviewException($"スレッド {threadId} は存在しません。") {
    /// <summary>指定されたスレッドの ID。</summary>
    public string ThreadId { get; } = threadId;
}

/// <summary>指定した PR が存在しない。</summary>
/// <param name="pullId">指定された PR の ID。</param>
public sealed class PullNotFoundException(string pullId) : ReviewException($"PR {pullId} は存在しません。") {
    /// <summary>指定された PR の ID。</summary>
    public string PullId { get; } = pullId;
}

/// <summary>PR がアーカイブ済みで変更できない。</summary>
/// <param name="pullId">PR の ID。</param>
public sealed class PullArchivedException(string pullId) : ReviewException($"PR {pullId} はアーカイブ済みのため変更できません。") {
    /// <summary>PR の ID。</summary>
    public string PullId { get; } = pullId;
}

/// <summary>同じ Head のアクティブな PR がすでにあるため、起票やアーカイブからの戻しができない。</summary>
/// <param name="existing">同じ Head のアクティブな PR。</param>
public sealed class DuplicatePullException(PullRequest existing)
    : ReviewException($"Head が「{existing.Head}」のアクティブな PR {existing.Id} がすでにあります。") {
    /// <summary>同じ Head のアクティブな PR の ID。</summary>
    public string ExistingPullId { get; } = existing.Id;
}
