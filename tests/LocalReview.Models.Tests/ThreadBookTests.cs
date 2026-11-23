namespace LocalReview.Models.Tests;

public sealed class ThreadBookTests {
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 作ったスレッドは新しいスレッドとしてClaudeに届ける() {
        var (book, thread) = CreateThread(ThreadBook.Empty);

        var events = book.CollectUndelivered();

        Assert.Equal("t-1", thread.Id);
        Assert.Equal(AgentEventKind.Created, Assert.Single(events).Kind);
        Assert.True(thread.IsAwaitingAgent());
    }

    [Fact]
    public void 届けた後は同じイベントを届けない() {
        var (book, thread) = CreateThread(ThreadBook.Empty);

        var delivered = book.MarkDelivered([thread.Id]);

        Assert.Empty(delivered.CollectUndelivered());
    }

    [Fact]
    public void 届けた後の人の返信は返信として届ける() {
        var (book, thread) = CreateThread(ThreadBook.Empty);
        book = book.MarkDelivered([thread.Id]);

        book = book.AddMessage(thread.Id, MessageAuthor.Human, "追記", Now)!.Value.Book;

        Assert.Equal(AgentEventKind.Replied, Assert.Single(book.CollectUndelivered()).Kind);
    }

    [Fact]
    public void Claudeの返信は届ける対象にせず返事待ちも解ける() {
        var (book, thread) = CreateThread(ThreadBook.Empty);
        book = book.MarkDelivered([thread.Id]);

        var (updated, replied) = book.AddMessage(thread.Id, MessageAuthor.Agent, "直します", Now)!.Value;

        Assert.Empty(updated.CollectUndelivered());
        Assert.False(replied.IsAwaitingAgent());
        Assert.Equal(["m-1", "m-2"], replied.Messages.Select(message => message.Id));
    }

    [Fact]
    public void 再び開くと再開として届ける() {
        var (book, thread) = CreateThread(ThreadBook.Empty);
        book = book.MarkDelivered([thread.Id]);
        book = book.SetResolved(thread.Id, true)!.Value.Book;

        book = book.SetResolved(thread.Id, false)!.Value.Book;

        Assert.Equal(AgentEventKind.Reopened, Assert.Single(book.CollectUndelivered()).Kind);
        Assert.Empty(book.MarkDelivered([thread.Id]).CollectUndelivered());
    }

    [Fact]
    public void 解決済みのスレッドは返事待ちにしない() {
        var (book, thread) = CreateThread(ThreadBook.Empty);

        var resolved = book.SetResolved(thread.Id, true)!.Value.Thread;

        Assert.False(resolved.IsAwaitingAgent());
    }

    [Fact]
    public void 存在しないスレッドへの操作はnullを返す() {
        Assert.Null(ThreadBook.Empty.AddMessage("t-9", MessageAuthor.Human, "本文", Now));
        Assert.Null(ThreadBook.Empty.SetResolved("t-9", true));
    }

    [Fact]
    public void 番号はスレッドと発言でそれぞれ増える() {
        var (book, _) = CreateThread(ThreadBook.Empty);

        var (_, second) = CreateThread(book);

        Assert.Equal("t-2", second.Id);
        Assert.Equal("m-2", second.Messages[0].Id);
    }

    private static (ThreadBook Book, ReviewThread Thread) CreateThread(ThreadBook book) {
        return book.Create("p-1", "src/a.cs", ThreadSide.New, 2, 3, ["b", "c"], "ここ大丈夫？", Now);
    }
}

public sealed class ThreadAnchorsTests {
    private static readonly IReadOnlyList<SideBySideRow> Rows = [
        Row(1, "a", 1, "a"),
        Row(2, "b", null, null),
        new SideBySideRow(null, new SideBySideCell(2, "B", DiffLineKind.Added), false),
        Row(3, "c", 3, "c"),
    ];

    [Fact]
    public void 列ごとに行番号と内容を対応させる() {
        var oldLines = ThreadAnchors.MapLines(Rows, ThreadSide.Old);
        var newLines = ThreadAnchors.MapLines(Rows, ThreadSide.New);

        Assert.Equal("b", oldLines[2]);
        Assert.Equal("B", newLines[2]);
    }

    [Fact]
    public void 範囲の行がそろっていればそのまま取り出す() {
        var snapshot = ThreadAnchors.TakeSnapshot(ThreadAnchors.MapLines(Rows, ThreadSide.New), 2, 3);

        Assert.Equal(["B", "c"], snapshot);
    }

    [Fact]
    public void 範囲に欠けた行があれば取り出さない() {
        Assert.Null(ThreadAnchors.TakeSnapshot(ThreadAnchors.MapLines(Rows, ThreadSide.New), 3, 5));
        Assert.Null(ThreadAnchors.TakeSnapshot(ThreadAnchors.MapLines(Rows, ThreadSide.New), 3, 2));
    }

    [Fact]
    public void 同じ位置の行の内容が変わればoutdatedにする() {
        var thread = ThreadBook.Empty.Create("p-1", "a.cs", ThreadSide.New, 2, 3, ["B", "c"], "本文", DateTimeOffset.UnixEpoch).Thread;
        var lines = ThreadAnchors.MapLines(Rows, ThreadSide.New);

        Assert.False(ThreadAnchors.IsOutdated(thread, lines));
        Assert.True(ThreadAnchors.IsOutdated(thread with { CodeSnapshot = ["b", "c"] }, lines));
        Assert.True(ThreadAnchors.IsOutdated(thread with { StartLine = 4, EndLine = 4 }, lines));
    }

    [Fact]
    public void 元の位置の行が一致すればその位置に表示する() {
        var thread = CreateThread(2, 3, ["b", "c"]);

        var location = ThreadAnchors.Locate(thread, Lines("a", "b", "c", "d"));

        Assert.Equal(new ThreadLocation(2, 3), location);
    }

    [Fact]
    public void 上に行が増えてずれたら新しい位置に付け直す() {
        var thread = CreateThread(2, 3, ["b", "c"]);

        var location = ThreadAnchors.Locate(thread, Lines("x", "y", "a", "b", "c", "d"));

        Assert.Equal(new ThreadLocation(4, 5), location);
    }

    [Fact]
    public void 同じ並びが複数か所にあれば付け直さない() {
        var thread = CreateThread(2, 3, ["b", "c"]);

        Assert.Null(ThreadAnchors.Locate(thread, Lines("x", "a", "b", "c", "b", "c")));
    }

    [Fact]
    public void 内容が変わって見つからなければ付け直さない() {
        var thread = CreateThread(2, 3, ["b", "c"]);

        Assert.Null(ThreadAnchors.Locate(thread, Lines("a", "b", "C")));
    }

    private static ReviewThread CreateThread(int startLine, int endLine, IReadOnlyList<string> snapshot) {
        return ThreadBook.Empty.Create("p-1", "a.cs", ThreadSide.New, startLine, endLine, snapshot, "本文", DateTimeOffset.UnixEpoch).Thread;
    }

    private static Dictionary<int, string> Lines(params string[] texts) {
        return texts.Select((text, index) => (Number: index + 1, Text: text)).ToDictionary(line => line.Number, line => line.Text);
    }

    private static SideBySideRow Row(int? oldNumber, string? oldText, int? newNumber, string? newText) {
        var left = oldNumber is null ? null : new SideBySideCell(oldNumber.Value, oldText!, newNumber is null ? DiffLineKind.Deleted : DiffLineKind.Context);
        var right = newNumber is null ? null : new SideBySideCell(newNumber.Value, newText!, oldNumber is null ? DiffLineKind.Added : DiffLineKind.Context);
        return new SideBySideRow(left, right, false);
    }
}
