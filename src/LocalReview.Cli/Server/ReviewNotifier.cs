using System.Text.Json;
using LocalReview.Applications;

namespace LocalReview.Cli.Server;

/// <summary>UI への通知を SSE のイベントとしてブロードキャストする。</summary>
/// <param name="hub">イベントハブ。</param>
public sealed class ReviewNotifier(EventHub hub) : IReviewNotifier {
    /// <summary>イベントハブ。</summary>
    private readonly EventHub _hub = hub;

    /// <inheritdoc/>
    public void ThreadsChanged(string path) {
        var data = JsonSerializer.Serialize(new ThreadsChangedEvent(path), ApiJsonContext.Default.ThreadsChangedEvent);
        _hub.Publish(new ServerEvent("threads", data));
    }

    /// <inheritdoc/>
    public void AgentWaitingChanged(bool isWaiting) {
        var data = JsonSerializer.Serialize(new AgentStateEvent(isWaiting), ApiJsonContext.Default.AgentStateEvent);
        _hub.Publish(new ServerEvent("agent", data));
    }

    /// <inheritdoc/>
    public void WorkTreeChanged() {
        _hub.Publish(new ServerEvent("changes", "{}"));
    }
}
