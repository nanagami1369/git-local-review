using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>UI に変更を通知する。</summary>
public interface IReviewNotifier {
    /// <summary>PR が起票・更新されたことを通知する。</summary>
    /// <param name="pullId">起票・更新した PR の ID。</param>
    void PullChanged(string pullId);

    /// <summary>lr wait の待機状態が変わったことを通知する。</summary>
    /// <param name="repositoryKeys">lr wait が待ち受けているリポジトリのキー。待ち受けている lr wait がなければ空。</param>
    void AgentWaitingChanged(IReadOnlyList<string> repositoryKeys);

    /// <summary>作業ツリーやブランチが変わり、PR の差分が変わった可能性があることを通知する。</summary>
    /// <param name="pullId">差分が変わった可能性のある PR の ID。</param>
    void DiffChanged(string pullId);

    /// <summary>設定が変わったことを通知する。</summary>
    /// <param name="settings">変わった後の設定。</param>
    void SettingsChanged(AppSettings settings);
}
