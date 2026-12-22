#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Talmidhon.Kit;

/// <summary>מצב דיבוג: המשתמש מפעיל, והוא נכבה לבד אחרי שבוע.</summary>
public static class DebugMode
{
    public static readonly TimeSpan Length = TimeSpan.FromDays(7);
    public static DateTimeOffset Until(DateTimeOffset now) => now + Length;
    /// <summary>תאריך רחוק משבוע פירושו שהשעון במחשב השתנה, ואז המצב כבוי ולא נשאר דלוק לתמיד.</summary>
    public static bool IsOn(DateTimeOffset? until, DateTimeOffset now) => until is { } end && end > now && end <= now + Length;
}

/// <summary>
/// דיווח על תקלה: מכין קובץ אחד מהיומן, והמשתמש שולח אותו בעצמו. התוכנה לא שולחת כלום.
/// </summary>
public static class FaultReport
{
    public const string Email = "talmidhon@gmail.com";

    /// <summary>facts: מצב התוכנה בשורות קצרות. more: יומנים נוספים, אם הם קיימים.</summary>
    public static string Create(string folder, KitApp app, LogFile log, IEnumerable<(string Name, object? Value)> facts, params string[] more)
    {
        Directory.CreateDirectory(folder);
        var text = new StringBuilder($"{app.Name} {app.Version}\n{DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}\n");
        foreach (var (name, value) in facts) text.Append($"{name}: {value ?? "-"}\n");
        foreach (var file in new List<string>(more) { log.PreviousPath, log.FilePath })
        {
            if (!File.Exists(file)) continue;
            text.Append($"\n===== {Path.GetFileName(file)}\n");
            try
            {
                using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                text.Append(reader.ReadToEnd());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { text.Append(ex.Message).Append('\n'); }
        }
        var path = Path.Combine(folder, $"{app.Name}-report.txt");
        // עם BOM, כדי שגם פנקס רשימות ישן יציג עברית
        File.WriteAllText(path, log.Clean(text.ToString()), new UTF8Encoding(true));
        return path;
    }
}

/// <summary>במצב דיבוג רושם כל בקשת רשת: לאן, מה חזר וכמה זמן לקח. בלי תוכן ובלי פרמטרים מהכתובת.</summary>
public sealed class NetTrace(LogFile log, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (!log.Detailed) return await base.SendAsync(request, token);
        var target = $"{request.Method} {request.RequestUri?.GetLeftPart(UriPartial.Path)}";
        var clock = Stopwatch.StartNew();
        try
        {
            var response = await base.SendAsync(request, token);
            log.Detail($"{target} -> {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} {response.Content.Headers.ContentLength} bytes, {clock.ElapsedMilliseconds} ms");
            return response;
        }
        catch (Exception ex) { log.Detail($"{target} -> {ex.GetType().Name}, {clock.ElapsedMilliseconds} ms"); throw; }
    }
}
