using System.Text.Json;
using LocalReview.Applications;
using LocalReview.Models;

namespace LocalReview.Cli.Server;

/// <summary>UI への通知を SSE のイベントとしてブロードキャストする。</summary>
/// <param name="hub">イベントハブ。</param>
public sealed class ReviewNotifier(EventHub hub) : IReviewNotifier {
    /// <summary>イベントハブ。</summary>
    private readonly EventHub _hub = hub;

    /// <inheritdoc/>
    public void PullChanged(string pullId) {
        var data = JsonSerializer.Serialize(new PullChangedEvent(pullId), ApiJsonContext.Default.PullChangedEvent);
        _hub.Publish(new ServerEvent("pull", data));
    }

    /// <inheritdoc/>
    public void AgentWaitingChanged(IReadOnlyList<string> repositoryKeys) {
        var data = JsonSerializer.Serialize(new AgentStateEvent(repositoryKeys), ApiJsonContext.Default.AgentStateEvent);
        _hub.Publish(new ServerEvent("agent", data));
    }

    /// <inheritdoc/>
    public void DiffChanged(string pullId) {
        var data = JsonSerializer.Serialize(new PullChangedEvent(pullId), ApiJsonContext.Default.PullChangedEvent);
        _hub.Publish(new ServerEvent("changes", data));
    }

    /// <inheritdoc/>
    public void SettingsChanged(AppSettings settings) {
        var data = JsonSerializer.Serialize(settings, ApiJsonContext.Default.AppSettings);
        _hub.Publish(new ServerEvent("settings", data));
    }
}
