#nullable enable
using System;

namespace Talmidhon.Kit;

/// <summary>מי התוכנה: שם קבוע, מאגר ההפצה, שם הקובץ להורדה והגרסה שרצה. נוצר מ-kit.json.</summary>
public sealed record KitApp(string Name, string Repository, string FileName, Version Version)
{
    public string GitHubFeed => $"https://raw.githubusercontent.com/{Repository}/main/version.json";
    /// <summary>גרסאות ניסיון, רק למי שהצטרף. גרסה ותיקה לא מכירה את הקובץ הזה.</summary>
    public string BetaFeed => $"https://raw.githubusercontent.com/{Repository}/main/version.beta.json";
    public string GitLabFeed => $"https://gitlab.com/{Repository}/-/raw/main/version.gitlab.json";
}

public static class Versions
{
    /// <summary>תמיד ארבעה מספרים, כך ש-1.0.1 ו-1.0.1.0 שוות, ו-1.0.1.2 חדשה משתיהן.</summary>
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    public static bool TryParse(string? text, out Version version)
    {
        var ok = Version.TryParse(text?.Trim().TrimStart('v'), out var parsed);
        version = ok ? Normalize(parsed!) : new(0, 0, 0, 0);
        return ok;
    }
}
