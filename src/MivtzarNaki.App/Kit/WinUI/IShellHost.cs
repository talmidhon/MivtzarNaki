#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Talmidhon.Kit;

/// <summary>הבחירות של המשתמש בתפריט. כל תוכנה שומרת אותן בקובץ ההגדרות שלה.</summary>
public sealed record MenuChoices(bool AutoUpdate, bool Beta, DateTimeOffset? DebugUntil, string? AutoTried);

/// <summary>מה שהמסך המשותף צריך לדעת על התוכנה.</summary>
public interface IShellHost
{
    LogFile Log { get; }
    MenuChoices Choices { get; }

    /// <summary>שומר. false כשהשמירה נכשלה, ואז הבחירה לא חלה.</summary>
    bool Save(MenuChoices choices);

    /// <summary>רק בצורה הרחבה: המשתמש הקטין את החלון, ולכן גם בפעם הבאה הוא לא ייפתח מוגדל.</summary>
    bool Windowed { get => false; set { } }

    /// <summary>פעולה באמצע, ולכן לא מעדכנים עכשיו.</summary>
    bool Busy { get; }

    /// <summary>false בהרצה שאין לה איפה להתקין, למשל בזמן פיתוח.</summary>
    bool CanInstall => true;

    /// <summary>רענון מהתפריט או F5, כולל בדיקת עדכון.</summary>
    Task RefreshAsync();

    Task<AppRelease?> FindUpdateAsync(CancellationToken token);

    /// <summary>תוספת קצרה להודעת העדכון, למשל גודל ההורדה.</summary>
    Task<string?> DescribeUpdateAsync(AppRelease release, CancellationToken token) => Task.FromResult<string?>(null);

    /// <summary>true כשהעדכון מתחיל, false כשהוא נכשל או בוטל. כאן חוסמים ומשחררים את הפקדים.</summary>
    void OnUpdating(bool started);

    /// <summary>מוריד, מאמת ומפעיל. רץ ברקע. אחריו המסך המשותף סוגר את התוכנה.</summary>
    Task InstallUpdateAsync(IProgress<double> progress, CancellationToken token);

    /// <summary>מכין קובץ דיווח ומחזיר את הנתיב. רץ ברקע.</summary>
    string CreateReport();
}
