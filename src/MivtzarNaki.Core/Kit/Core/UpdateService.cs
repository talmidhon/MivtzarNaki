#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Talmidhon.Kit;

/// <summary>בודק ומוריד עדכון: קודם GitHub, ואם הוא חסום או נכשל, GitLab.</summary>
public sealed class UpdateService(HttpClient http, KitApp app, Action<string, Exception>? log = null)
{
    private UpdateFeed? _source;

    /// <summary>הגרסה שמוצעת, עם הטקסטים בשפת המשתמש. null כשאין.</summary>
    public AppRelease? Offered { get; private set; }

    /// <summary>true כשאף מקור לא ענה, ולכן לא ידוע אם יש עדכון.</summary>
    public bool Failed { get; private set; }

    /// <summary>המשתמש הצטרף לגרסאות ניסיון. הוא מקבל גם אותן וגם כל גרסה רשמית, לפי החדשה מביניהן.</summary>
    public bool Beta { get; set; }

    private IReadOnlyList<UpdateFeed> Sources()
    {
#if DEBUG
        // בדיקה מול שרת מקומי בלבד. לא קיים בגרסה שמופצת.
        if (Uri.TryCreate(Environment.GetEnvironmentVariable("KIT_TEST_FEED"), UriKind.Absolute, out var test) && test.IsLoopback) return [new(http, app, test)];
#endif
        return [new(http, app, new(app.GitHubFeed)), new(http, app, new(app.GitLabFeed))];
    }

    public async Task<AppRelease?> CheckAsync(CancellationToken token)
    {
        (UpdateFeed Source, AppRelease? Found)? answer = null;
        foreach (var source in Sources())
        {
            try { answer = (source, await source.CheckAsync(token)); break; }
            catch (Exception ex) when (!token.IsCancellationRequested) { log?.Invoke($"update check: {source.Address.Host}", ex); }
        }
        if (Beta && await CheckBetaAsync(token) is { } trial && IsNewer(trial.Found, answer?.Found)) answer = trial;
        (_source, Failed) = (answer?.Source, answer is null);
        return Offered = answer?.Found?.For(app.Version, Texts.Current);
    }

    private static bool IsNewer(AppRelease trial, AppRelease? regular) =>
        regular is null || (Versions.TryParse(trial.Version, out var t) && Versions.TryParse(regular.Version, out var r) && t > r);

    /// <summary>תקלה כאן לא פוגעת בבדיקה הרגילה.</summary>
    private async Task<(UpdateFeed Source, AppRelease Found)?> CheckBetaAsync(CancellationToken token)
    {
        var address = new Uri(app.BetaFeed);
#if DEBUG
        if (Sources()[0].Address is { IsLoopback: true } test) address = new(test, "version.beta.json");
#endif
        var source = new UpdateFeed(http, app, address);
        try { return await source.CheckAsync(token) is { } found ? (source, found) : null; }
        // כשאין גרסת ניסיון, גם הקובץ עצמו לא קיים
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
        catch (Exception ex) when (!token.IsCancellationRequested) { log?.Invoke("update check: beta", ex); return null; }
    }

    /// <summary>מוריד את הגרסה שהוצעה ומאמת אותה. המקור השני מתקבל רק אם הוא מציע בדיוק אותו קובץ.</summary>
    public async Task<AppRelease> DownloadAsync(string path, IProgress<double>? progress, CancellationToken token)
    {
        if (Offered is not { } release || _source is null) throw new KitException("kit.update.none");
        try { await _source.DownloadAsync(release, path, progress, token); return release; }
        catch (Exception failure) when (!token.IsCancellationRequested)
        {
            log?.Invoke($"update download: {_source.Address.Host}", failure);
            foreach (var source in Sources().Where(s => s.Address != _source.Address))
            {
                try
                {
                    if (await source.CheckAsync(token) is not { } other || !string.Equals(other.Sha256, release.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
                    await source.DownloadAsync(other, path, progress, token);
                    return release;
                }
                catch (Exception ex) when (!token.IsCancellationRequested) { log?.Invoke($"update download: {source.Address.Host}", ex); }
            }
            throw;
        }
    }
}

public static class AutoUpdate
{
    /// <summary>
    /// האם להתקין לבד עכשיו. רק כשהמשתמש הפעיל את המתג, אין פעולה באמצע, והחלון לא בשימוש.
    /// lastTried: הגרסה שכבר נוסתה לבד. כל גרסה מנוסה פעם אחת, כדי שעדכון שנכשל ושוחזר לא יחזור על עצמו בלי סוף.
    /// בכל מצב אחר מוצגת ההודעה עם הכפתור.
    /// </summary>
    public static bool ShouldInstall(bool enabled, string? offered, string? lastTried, bool working, bool windowInUse) =>
        enabled && offered is not null && offered != lastTried && !working && !windowInUse;
}
