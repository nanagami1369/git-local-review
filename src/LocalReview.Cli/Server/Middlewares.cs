using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalReview.Applications;

namespace LocalReview.Cli.Server;

/// <summary>
/// 他のサイトやプロセスからのリクエストを拒む。
/// Host ヘッダー（DNS リバインディング対策）、認証トークン、更新系の Origin ヘッダーを検証する。
/// </summary>
/// <param name="next">次のミドルウェア。</param>
/// <param name="identity">このサーバーの接続先の情報。</param>
/// <param name="activity">アクティビティトラッカー。</param>
public sealed class AccessGuard(RequestDelegate next, ServerIdentity identity, ActivityTracker activity) {
    /// <summary>ブラウザに渡すトークンの Cookie 名。</summary>
    private const string TokenCookieName = "lr_token";

    /// <summary>次のミドルウェア。</summary>
    private readonly RequestDelegate _next = next;

    /// <summary>このサーバーの接続先の情報。</summary>
    private readonly ServerIdentity _identity = identity;

    /// <summary>アクティビティトラッカー。</summary>
    private readonly ActivityTracker _activity = activity;

    /// <summary>リクエストを検証し、問題がなければ次のミドルウェアへ渡す。</summary>
    /// <param name="context">HttpContext。</param>
    /// <returns>処理の完了を表すタスク。</returns>
    public async Task InvokeAsync(HttpContext context) {
        var request = context.Request;
        if (!string.Equals(request.Host.Value, _identity.ExpectedHost, StringComparison.OrdinalIgnoreCase)) {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // lr open が開く URL（/?token=... や /pulls/p-7?token=...）。トークンを Cookie に移し、URL からトークンを消して開き直す。
        if (HttpMethods.IsGet(request.Method) && !request.Path.StartsWithSegments("/api") && request.Query.TryGetValue("token", out var queryToken)) {
            if (!IsValidToken(queryToken.ToString())) {
                await WritePlainAsync(context, StatusCodes.Status401Unauthorized, "トークンが無効です。lr open で開き直してください。");
                return;
            }
            context.Response.Cookies.Append(TokenCookieName, _identity.Token, new CookieOptions {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
            });
            // 「//」で始まるパスは別のホストへの URL として解釈されるので、トップに戻す。
            var path = request.Path.Value ?? "/";
            context.Response.Redirect(path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("/\\", StringComparison.Ordinal) ? "/" : path);
            return;
        }

        if (!IsAuthenticated(request)) {
            await WritePlainAsync(context, StatusCodes.Status401Unauthorized, "認証されていません。lr open で開き直してください。");
            return;
        }

        if (!HttpMethods.IsGet(request.Method) && request.Headers.Origin.Count > 0
            && !string.Equals(request.Headers.Origin.ToString(), _identity.ExpectedOrigin, StringComparison.OrdinalIgnoreCase)) {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        _activity.Touch();
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers.CacheControl = "no-store";
        await _next(context);
    }

    /// <summary>Authorization ヘッダーか Cookie に正しいトークンがあるか検証する。</summary>
    /// <param name="request">リクエスト。</param>
    /// <returns>正しいトークンがあれば <see langword="true"/>。</returns>
    private bool IsAuthenticated(HttpRequest request) {
        var authorization = request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer ", StringComparison.Ordinal) && IsValidToken(authorization["Bearer ".Length..])) {
            return true;
        }
        return request.Cookies.TryGetValue(TokenCookieName, out var cookie) && IsValidToken(cookie);
    }

    /// <summary>トークンを、処理時間から推測されない方法で比べる。</summary>
    /// <param name="candidate">比べるトークン。</param>
    /// <returns>一致すれば <see langword="true"/>。</returns>
    private bool IsValidToken(string? candidate) {
        if (candidate is null) {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(_identity.Token));
    }

    /// <summary>文字列のレスポンスを書く。</summary>
    /// <param name="context">HttpContext。</param>
    /// <param name="statusCode">ステータスコード。</param>
    /// <param name="message">本文。</param>
    /// <returns>書き込みの完了を表すタスク。</returns>
    private static Task WritePlainAsync(HttpContext context, int statusCode, string message) {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(message);
    }
}

/// <summary>処理中の例外を JSON のエラーレスポンスに変える。</summary>
/// <param name="next">次のミドルウェア。</param>
public sealed class ErrorResponder(RequestDelegate next) {
    /// <summary>次のミドルウェア。</summary>
    private readonly RequestDelegate _next = next;

    /// <summary>次のミドルウェアを呼び、例外が出たらエラーレスポンスを書く。</summary>
    /// <param name="context">HttpContext。</param>
    /// <returns>処理の完了を表すタスク。</returns>
    public async Task InvokeAsync(HttpContext context) {
        try {
            await _next(context);
        } catch (ThreadNotFoundException exception) {
            await WriteErrorAsync(context, StatusCodes.Status404NotFound, exception.Message);
        } catch (PullNotFoundException exception) {
            await WriteErrorAsync(context, StatusCodes.Status404NotFound, exception.Message);
        } catch (DuplicatePullException exception) {
            await WriteErrorAsync(context, StatusCodes.Status409Conflict, exception.Message, exception.ExistingPullId);
        } catch (PullArchivedException exception) {
            await WriteErrorAsync(context, StatusCodes.Status423Locked, exception.Message);
        } catch (ReviewException exception) {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, exception.Message);
        } catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) {
            // UI 側がリクエストを取り消しただけなので何もしない。
        } catch (Exception exception) when (!context.Response.HasStarted) {
            await WriteErrorAsync(context, StatusCodes.Status500InternalServerError, $"予期しないエラーが発生しました: {exception.Message}");
        }
    }

    /// <summary>エラーのレスポンスを書く。</summary>
    /// <param name="context">HttpContext。</param>
    /// <param name="statusCode">ステータスコード。</param>
    /// <param name="message">ユーザーに表示するメッセージ。</param>
    /// <param name="pullId">エラーに関係する PR の ID。</param>
    /// <returns>書き込みの完了を表すタスク。</returns>
    private static async Task WriteErrorAsync(HttpContext context, int statusCode, string message, string? pullId = null) {
        if (context.Response.HasStarted) {
            return;
        }
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(context.Response.Body, new ErrorResponse(message, pullId), ApiJsonContext.Default.ErrorResponse);
    }
}
