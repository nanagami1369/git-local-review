using System.Text.Json;
using LocalReview.Applications;

namespace LocalReview.Cli.Server;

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
