using LocalReview.Models;

namespace LocalReview.Applications;

/// <summary>ユーザーに表示するエラー。メッセージはそのまま UI やコンソールに出す。</summary>
/// <param name="message">ユーザーに表示するメッセージ。</param>
public class ReviewException(string message) : Exception(message);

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

/// <summary>同じ Head のアーカイブ済みでない PR がすでにあるため、起票やアーカイブからの戻しができない。</summary>
/// <param name="existing">同じ Head のアーカイブ済みでない PR。</param>
public sealed class DuplicatePullException(PullRequest existing)
    : ReviewException($"Head が「{existing.Head}」のアーカイブ済みでない PR {existing.Id} がすでにあります。") {
    /// <summary>同じ Head のアーカイブ済みでない PR の ID。</summary>
    public string ExistingPullId { get; } = existing.Id;
}
