#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Talmidhon.Kit;

/// <summary>
/// הטקסטים של התוכנה. קובץ JSON לכל שפה (lang/he.json, lang/en.json), ומשתנים בסוגריים מסולסלים: "גרסה {version}".
/// טקסט שחסר בתרגום מוצג בעברית. לשפה שאין לה קובץ מוצגת אנגלית אם יש, ואם לא, עברית.
/// </summary>
public sealed partial class Texts
{
    public const string Default = "he";
    private readonly IReadOnlyDictionary<string, string> _own, _hebrew;

    public static Texts Current { get; private set; } = Load(typeof(Texts).Assembly, Default);
    public string Language { get; }
    public bool RightToLeft { get; }

    public Texts(string language, IReadOnlyDictionary<string, string> own, IReadOnlyDictionary<string, string> hebrew)
    {
        (Language, _own, _hebrew) = (language, own, hebrew);
        RightToLeft = language is "he" or "yi" or "ar";
    }

    /// <summary>נקרא פעם אחת בפתיחה. chosen: השפה שנבחרה בהגדרות, או null כדי ללכת לפי Windows.</summary>
    public static Texts Use(string? chosen = null, Assembly? assembly = null) =>
        Current = Load(assembly ?? typeof(Texts).Assembly, chosen ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    public static Texts Load(Assembly assembly, string wanted)
    {
        // תוכנה קובעת אילו שפות יש לה. לערכה לבדה (בבדיקות) יש השפות שלה.
        var app = Languages(assembly, "app");
        var available = app.Count > 0 ? app : Languages(assembly, "kit");
        var language = available.Contains(wanted) ? wanted : available.Contains("en") ? "en" : Default;
        return new(language, Read(assembly, language), Read(assembly, Default));
    }

    public static IReadOnlyList<string> Languages(Assembly assembly, string owner)
    {
        var prefix = owner + ".lang.";
        return assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
            .Select(n => n[prefix.Length..^5]).ToList();
    }

    private static Dictionary<string, string> Read(Assembly assembly, string language)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var owner in new[] { "kit", "app" })
        {
            using var stream = assembly.GetManifestResourceStream($"{owner}.lang.{language}.json");
            if (stream is null) continue;
            // תוכנה יכולה לנסח אחרת טקסט של הערכה
            foreach (var (key, value) in JsonSerializer.Deserialize(stream, KitJson.Default.DictionaryStringString)!) all[key] = value;
        }
        return all;
    }

    /// <summary>קיצור ל-Current.Get. נוח עם using static.</summary>
    public static string Say(string key, params (string Name, object? Value)[] values) => Current.Get(key, values);

    /// <summary>מפתח שלא קיים בשום שפה מוחזר כמו שהוא, כדי שהתקלה תיראה ולא תפיל את התוכנה.</summary>
    public string Get(string key, params (string Name, object? Value)[] values)
    {
        if (!(_own.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text)) && !_hebrew.TryGetValue(key, out text)) return key;
        if (values.Length == 0) return text;
        return Placeholder().Replace(text, m =>
        {
            foreach (var (name, value) in values)
                if (name == m.Groups[1].Value) return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
            return m.Value;
        });
    }

    [GeneratedRegex(@"\{(\w+)\}")] private static partial Regex Placeholder();
}
