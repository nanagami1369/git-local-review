namespace LocalReview.Cli.Server;

/// <summary>エラーのレスポンス。</summary>
/// <param name="Message">ユーザーに表示するメッセージ。</param>
/// <param name="PullId">エラーに関係する PR の ID。同じ Head のアクティブな PR がすでにあるときに、その ID を入れる。</param>
public sealed record ErrorResponse(string Message, string? PullId = null);
