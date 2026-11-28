using System.Threading.Channels;

namespace LocalReview.Cli.Server;

/// <summary>UI へ送るイベントを、接続中のすべての UI にブロードキャストする。</summary>
public sealed class EventHub {
    /// <summary>購読者一覧のロック。</summary>
    private readonly Lock _gate = new();

    /// <summary>接続中の UI ごとの送信キュー。</summary>
    private readonly List<Channel<ServerEvent>> _subscribers = [];

    /// <summary>イベントの購読を開始する。</summary>
    /// <returns>イベントのチャネル。購読を解除するときは <see cref="Unsubscribe"/> を呼ぶ。</returns>
    public Channel<ServerEvent> Subscribe() {
        var channel = Channel.CreateBounded<ServerEvent>(new BoundedChannelOptions(100) {
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        lock (_gate) {
            _subscribers.Add(channel);
        }
        return channel;
    }

    /// <summary>イベントの購読を解除する。</summary>
    /// <param name="channel">購読を解除するチャネル。</param>
    public void Unsubscribe(Channel<ServerEvent> channel) {
        lock (_gate) {
            _subscribers.Remove(channel);
        }
        channel.Writer.TryComplete();
    }

    /// <summary>イベントをブロードキャストする。</summary>
    /// <param name="serverEvent">ブロードキャストするイベント。</param>
    public void Publish(ServerEvent serverEvent) {
        lock (_gate) {
            foreach (var subscriber in _subscribers) {
                subscriber.Writer.TryWrite(serverEvent);
            }
        }
    }
}

/// <summary>UI へ送るイベント。</summary>
/// <param name="Name">イベント名。</param>
/// <param name="Data">イベントのデータ（JSON）。</param>
public sealed record ServerEvent(string Name, string Data);
