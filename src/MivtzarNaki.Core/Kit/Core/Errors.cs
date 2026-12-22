#nullable enable
using System;
using System.Net;
using System.Net.Http;

namespace Talmidhon.Kit;

/// <summary>תקלה עם הסבר למשתמש. הנוסח נמצא בקובצי השפה, לפי המפתח.</summary>
public class KitException(string key, Exception? inner = null) : Exception(Texts.Current.Get(key), inner)
{
    public string Key { get; } = key;
}

/// <summary>הסינון ענה 418: הבקשה נחסמה בכוונה, וניסיון חוזר לא יעזור.</summary>
public sealed class BlockedByFilterException() : KitException("kit.blocked");

/// <summary>הגיע דף אינטרנט במקום קובץ (דף חסימה או דף כניסה).</summary>
public sealed class WebPageInsteadOfFileException() : KitException("kit.webpage");

/// <summary>תקלה זמנית בשרת, עם זמן ההמתנה שהשרת ביקש.</summary>
public sealed class TemporaryServerException(TimeSpan? retryAfter, HttpStatusCode code) : HttpRequestException(null, null, code)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
