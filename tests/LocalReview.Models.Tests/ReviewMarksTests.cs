namespace LocalReview.Models.Tests;

public sealed class ReviewMarksTests {
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 記録がなければUnreviewed() {
        Assert.Equal(ReviewStatus.Unreviewed, ReviewMarks.Find([], Change("a.cs", "v1")));
    }

    [Fact]
    public void パスと内容が一致する記録のステータスを返す() {
        var marks = ReviewMarks.Apply([], new ReviewMark("a.cs", "v1", ReviewStatus.Reviewed, Now));

        Assert.Equal(ReviewStatus.Reviewed, ReviewMarks.Find(marks, Change("a.cs", "v1")));
    }

    [Fact]
    public void 内容が変わるとUnreviewedに戻り元の内容に戻ればステータスも戻る() {
        var marks = ReviewMarks.Apply([], new ReviewMark("a.cs", "v1", ReviewStatus.Rejected, Now));

        Assert.Equal(ReviewStatus.Unreviewed, ReviewMarks.Find(marks, Change("a.cs", "v2")));
        Assert.Equal(ReviewStatus.Rejected, ReviewMarks.Find(marks, Change("a.cs", "v1")));
    }

    [Fact]
    public void 内容が分からないファイルはUnreviewed() {
        var marks = ReviewMarks.Apply([], new ReviewMark("a.cs", "v1", ReviewStatus.Reviewed, Now));

        Assert.Equal(ReviewStatus.Unreviewed, ReviewMarks.Find(marks, Change("a.cs", null)));
    }

    [Fact]
    public void 同じパスと内容に付け直すと置き換わる() {
        var marks = ReviewMarks.Apply([], new ReviewMark("a.cs", "v1", ReviewStatus.Pending, Now));
        marks = ReviewMarks.Apply(marks, new ReviewMark("a.cs", "v1", ReviewStatus.Reviewed, Now.AddMinutes(1)));

        Assert.Single(marks);
        Assert.Equal(ReviewStatus.Reviewed, ReviewMarks.Find(marks, Change("a.cs", "v1")));
    }

    [Fact]
    public void Unreviewedを付けると記録を消す() {
        var marks = ReviewMarks.Apply([], new ReviewMark("a.cs", "v1", ReviewStatus.Reviewed, Now));
        marks = ReviewMarks.Apply(marks, new ReviewMark("a.cs", "v1", ReviewStatus.Unreviewed, Now));

        Assert.Empty(marks);
    }

    [Fact]
    public void 一つのパスの記録は上限を超えると古いものから消す() {
        IReadOnlyList<ReviewMark> marks = [];
        for (var i = 0; i <= ReviewMarks.MaxMarksPerPath; i++) {
            marks = ReviewMarks.Apply(marks, new ReviewMark("a.cs", $"v{i}", ReviewStatus.Reviewed, Now.AddMinutes(i)));
        }
        marks = ReviewMarks.Apply(marks, new ReviewMark("b.cs", "v0", ReviewStatus.Reviewed, Now));

        Assert.Equal(ReviewMarks.MaxMarksPerPath, marks.Count(mark => mark.Path == "a.cs"));
        Assert.Equal(ReviewStatus.Unreviewed, ReviewMarks.Find(marks, Change("a.cs", "v0")));
        Assert.Equal(ReviewStatus.Reviewed, ReviewMarks.Find(marks, Change("b.cs", "v0")));
    }

    private static FileChange Change(string path, string? contentId) {
        return new FileChange(path, null, FileChangeKind.Modified, 1, 1, false, false, contentId);
    }
}
