#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Talmidhon.Kit;

/// <summary>
/// יומן אחד לתוכנה. המשתמש עשוי לשלוח אותו בדיווח, ולכן שמות ופרטים אישיים נמחקים לפני הכתיבה.
/// root: תיקיית התוכנה. הנתיב שלה עלול לכלול שם של אדם או מוסד, ולכן נכתב במקומו &lt;app&gt;.
/// </summary>
public sealed partial class LogFile(string path, KitApp app, string? root = null)
{
    private const int MaxBytes = 512 * 1024, MaxMessage = 2000, MaxError = 8000;
    private readonly object _gate = new();
    private readonly string? _root = root is null ? null : Path.TrimEndingDirectorySeparator(root);
    private bool _introduced;

    public string FilePath => path;
    public string PreviousPath => path + ".previous";
    /// <summary>מצב דיבוג: נרשמות גם השורות של Detail, וגם הפירוט המלא של תקלות רשת רגילות.</summary>
    public bool Detailed { get; set; }

    public void Detail(string message) { if (Detailed) Write(message); }

    public void Write(string message, Exception? error = null)
    {
        if (message.Length > MaxMessage) message = message[..MaxMessage];
        var line = $"[{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}] {message}";
        lock (_gate)
        {
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) File.Move(path, PreviousPath, true);
                var detail = error?.ToString();
                // חוסר חיבור הוא דבר רגיל: שורה אחת מספיקה
                if (error is not null && !Detailed && IsNoConnection(error)) { line += " — " + error.Message.ReplaceLineEndings(" "); detail = null; }
                if (detail?.Length > MaxError) detail = detail[..MaxError];
                var intro = _introduced ? "" : $"--- {app.Name} {app.Version} | {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture} | {Drive()}\n";
                File.AppendAllText(path, Clean(intro + line + (detail is null ? "" : "\n" + detail) + "\n"), Encoding.UTF8);
                _introduced = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }

    /// <summary>הנתיב עצמו אישי, אבל חשוב לדעת אם זה התקן נייד, כונן רשת או המחשב.</summary>
    private string Drive()
    {
        try { return _root is not null && Path.GetPathRoot(_root) is { Length: > 0 } drive ? new DriveInfo(drive).DriveType.ToString() : "-"; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return "-"; }
    }

    public string Clean(string text)
    {
        if (_root is { Length: > 3 }) text = text.Replace(_root, "<app>", StringComparison.OrdinalIgnoreCase);
        return Scrub(text);
    }

    /// <summary>מוחק את שם המשתמש, שם המחשב וכתובות מייל.</summary>
    public static string Scrub(string text)
    {
        text = UserFolder().Replace(text, "<user>");
        text = Email().Replace(text, "<email>");
        text = Hide(text, Environment.UserName, "<user>");
        return Hide(text, Environment.MachineName, "<computer>");
    }

    // שם של אות או שתיים מופיע גם בתוך מילים רגילות
    private static string Hide(string text, string name, string mark) =>
        name.Length < 3 ? text : Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", mark, RegexOptions.IgnoreCase);

    /// <summary>תקלות רגילות ברשת חסומה או מנותקת.</summary>
    public static bool IsNoConnection(Exception error)
    {
        for (var e = error; e is not null; e = e.InnerException)
            if (e is BlockedByFilterException or WebPageInsteadOfFileException || e is SocketException
                {
                    SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData
                        or SocketError.NetworkUnreachable or SocketError.NetworkDown or SocketError.HostUnreachable
                }) return true;
        return false;
    }

    [GeneratedRegex(@"(?<=[\\/]Users[\\/])[^\\/\r\n""'|:]+", RegexOptions.IgnoreCase)] private static partial Regex UserFolder();
    [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")] private static partial Regex Email();
}
