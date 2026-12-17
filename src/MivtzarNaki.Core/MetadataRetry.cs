using System.Net;
using System.Diagnostics;

namespace MivtzarNaki.Core;

public sealed class TemporaryServerException(TimeSpan? retryAfter) : HttpRequestException
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>A filter answered 418: it blocked the request on purpose, so asking again does not help.</summary>
public sealed class BlockedByFilterException() : HttpRequestException(
    "הסינון חסם את הבקשה. ניסיון חוזר לא יעזור; אפשר לפנות לספק הסינון.", null, (HttpStatusCode)418);

/// <summary>A web page came where a file should be (a block page, a login page). Says nothing of who sent it.</summary>
public sealed class WebPageInsteadOfFileException() : Exception(
    "התקבל דף אינטרנט במקום קובץ ההורדה. ייתכן שהסינון או הרשת חוסמים את ההורדה.");

public static class MetadataRetry
{
    public static void EnsureNotBlocked(HttpResponseMessage response)
    {
        if ((int)response.StatusCode == 418) throw new BlockedByFilterException();
    }
    /// <summary>Only a clear web page counts; any other type goes on to the usual checks.</summary>
    public static void EnsureFile(HttpResponseMessage response)
    {
        if (response.Content.Headers.ContentType?.MediaType is { } type &&
            (type.Equals("text/html", StringComparison.OrdinalIgnoreCase) || type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)))
            throw new WebPageInsteadOfFileException();
    }
    /// <summary>An executable starts with MZ; a page starts with "&lt;", maybe after a byte order mark or blanks.</summary>
    public static bool LooksLikeWebPage(ReadOnlySpan<byte> start)
    {
        if (start.Length >= 3 && start[0] == 0xEF && start[1] == 0xBB && start[2] == 0xBF) start = start[3..];
        foreach (var b in start)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') continue;
            return b == (byte)'<';
        }
        return false;
    }
    public static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken token,
        TimeSpan? budget = null, TimeSpan? attemptLimit = null, TimeSpan? delay = null)
    {
        var total = budget ?? TimeSpan.FromSeconds(240); // Very slow lines are normal for our users.
        var clock = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(total);
        for (var attempt = 0; ; attempt++)
        {
            using var single = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            single.CancelAfter(attemptLimit ?? TimeSpan.FromSeconds(90));
            try { return await action(single.Token); }
            catch (Exception ex) when (attempt < 2 && !deadline.IsCancellationRequested && IsTransient(ex))
            {
                var pause = ex is TemporaryServerException { RetryAfter: { } retry } ? retry : (delay ?? TimeSpan.FromMilliseconds(300)) * (attempt + 1);
                if (pause < TimeSpan.Zero) pause = TimeSpan.Zero;
                if (pause >= total - clock.Elapsed) throw;
                await Task.Delay(pause, deadline.Token);
            }
        }
    }
    private static bool IsTransient(Exception ex) => ex is OperationCanceledException ||
        ex is HttpRequestException request && request.HttpRequestError != HttpRequestError.SecureConnectionError &&
        (request.StatusCode is null || IsTemporary(request.StatusCode.Value));
    private static bool IsTemporary(HttpStatusCode code) => code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
    public static void EnsureSuccess(HttpResponseMessage response)
    {
        EnsureNotBlocked(response);
        if (IsTemporary(response.StatusCode))
            throw new TemporaryServerException(response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow));
        response.EnsureSuccessStatusCode();
    }
}
