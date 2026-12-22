#nullable enable
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Talmidhon.Kit;

/// <summary>ניסיונות חוזרים וזיהוי חסימות.</summary>
public static class Net
{
    public static void EnsureNotBlocked(HttpResponseMessage response)
    {
        if ((int)response.StatusCode == 418) throw new BlockedByFilterException();
    }

    public static void EnsureSuccess(HttpResponseMessage response)
    {
        EnsureNotBlocked(response);
        if (IsTemporary(response.StatusCode))
            throw new TemporaryServerException(response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow), response.StatusCode);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>רק דף אינטרנט ברור נפסל כאן. כל סוג אחר ממשיך לאימות הרגיל.</summary>
    public static void EnsureNotWebPage(HttpResponseMessage response)
    {
        if (response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() is "text/html" or "application/xhtml+xml")
            throw new WebPageInsteadOfFileException();
    }

    /// <summary>תחילת הקובץ: תוכנה מתחילה ב-MZ, ודף מתחיל ב-"&lt;", אולי אחרי BOM או רווחים.</summary>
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

    public static async Task<T> RetryAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken token,
        TimeSpan? budget = null, TimeSpan? attemptLimit = null, TimeSpan? delay = null)
    {
        // קו איטי מאוד הוא מצב רגיל אצל חלק מהמשתמשים
        var total = budget ?? TimeSpan.FromSeconds(240);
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

    private static bool IsTemporary(HttpStatusCode code) => code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
        or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
}
