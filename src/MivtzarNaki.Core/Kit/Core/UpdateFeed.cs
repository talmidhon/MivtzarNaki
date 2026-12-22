#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Talmidhon.Kit;

/// <summary>
/// מקור עדכון אחד (GitHub או GitLab). מקבלים רק https, רק את המאגר של התוכנה ורק את שם הקובץ שלה,
/// ומאמתים SHA-256 לכל קובץ שיורד. בכל כישלון נשארים בגרסה הנוכחית.
/// </summary>
public sealed class UpdateFeed(HttpClient http, KitApp app, Uri feed)
{
    // גרסאות ותיקות דוחות קובץ גדול יותר, ולכן זה גם הגבול בסקריפט הפרסום
    public const int MaxFeedBytes = 64 * 1024;
    private const long MaxFileBytes = 512L * 1024 * 1024;
    private const string GitHub = "github.com", GitLab = "gitlab.com";
    private bool OnGitLab => feed.Host == GitLab;
#if DEBUG
    private bool Local => feed.IsLoopback;
#else
    private static bool Local => false;
#endif
    public Uri Address => feed;

    public Task<AppRelease?> CheckAsync(CancellationToken token) => Net.RetryAsync(CheckOnceAsync, token);

    private async Task<AppRelease?> CheckOnceAsync(CancellationToken token)
    {
        if (!Local && feed.Scheme != "https") throw new KitException("kit.feed.redirect");
        using var request = new HttpRequestMessage(HttpMethod.Get, feed);
        request.Headers.CacheControl = new() { NoCache = true };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        Net.EnsureSuccess(response);
        if (response.RequestMessage?.RequestUri is { } final && (final.Scheme != feed.Scheme || final.Host != feed.Host || final.AbsolutePath != feed.AbsolutePath))
            throw new KitException("kit.feed.redirect");
        Net.EnsureNotWebPage(response);

        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var bounded = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            if (bounded.Length + read > MaxFeedBytes) throw new KitException("kit.feed.large");
            bounded.Write(buffer, 0, read);
        }
        AppRelease release;
        try { release = JsonSerializer.Deserialize(bounded.ToArray(), KitJson.Default.AppRelease) ?? throw new KitException("kit.feed.invalid"); }
        catch (JsonException ex) { throw new KitException("kit.feed.invalid", ex); }

        // גרסה שאינה חדשה יותר פשוט לא מוצעת. רק גרסה חדשה צריכה לעבור אימות.
        if (Versions.TryParse(release.Version, out var offered) && offered <= Versions.Normalize(app.Version)) return null;
        Validate(release);
        return release;
    }

    /// <summary>הקישור חייב להתאים בדיוק לקובץ של הגרסה הזאת במאגר ההפצה.</summary>
    public void Validate(AppRelease release)
    {
        if (!Versions.TryParse(release.Version, out _) || !Hashing.IsHash(release.Sha256)) throw new KitException("kit.feed.invalid");
        if (!Uri.TryCreate(release.DownloadUrl, UriKind.Absolute, out var uri)) throw new KitException("kit.feed.link");
        if (Local && uri.IsLoopback) return;
        var version = release.Version!.Trim().TrimStart('v');
        var (host, path) = OnGitLab
            ? (GitLab, $"/{app.Repository}/-/raw/bin-{version}/{app.FileName}")
            : (GitHub, $"/{app.Repository}/releases/download/v{version}/{app.FileName}");
        if (uri.Scheme != "https" || uri.Host != host || !uri.IsDefaultPort || uri.AbsolutePath != path
            || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new KitException("kit.feed.link");
    }

    /// <summary>מוריד לנתיב, מאמת ומחזיר. קובץ חלקי או שגוי נמחק.</summary>
    public async Task DownloadAsync(AppRelease release, string path, IProgress<double>? progress, CancellationToken token)
    {
        Validate(release);
        try
        {
            using var headers = CancellationTokenSource.CreateLinkedTokenSource(token);
            headers.CancelAfter(TimeSpan.FromSeconds(90));
            using var response = await http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, headers.Token);
            Net.EnsureSuccess(response);
            if (!Local && response.RequestMessage?.RequestUri is { } final && (final.Scheme != "https" || !(OnGitLab ? final.Host == GitLab
                    : final.Host == GitHub || final.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))))
                throw new KitException("kit.file.redirect");
            Net.EnsureNotWebPage(response);

            var total = response.Content.Headers.ContentLength;
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true))
            {
                var buffer = new byte[128 * 1024];
                long written = 0;
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
                while (true)
                {
                    // רק קו שנעצר לגמרי נכשל, לא קו איטי
                    stall.CancelAfter(TimeSpan.FromSeconds(90));
                    var read = await input.ReadAsync(buffer, stall.Token);
                    if (read == 0) break;
                    if (written == 0 && Net.LooksLikeWebPage(buffer.AsSpan(0, read))) throw new WebPageInsteadOfFileException();
                    if ((written += read) > MaxFileBytes) throw new KitException("kit.file.large");
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    if (total > 0) progress?.Report(Math.Min(1, (double)written / total.Value));
                }
            }
            if (!string.Equals(await Hashing.HashAsync(path, token), release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new KitException("kit.file.hash");
        }
        catch
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
