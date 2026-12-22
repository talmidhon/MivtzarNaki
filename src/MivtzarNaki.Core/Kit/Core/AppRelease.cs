#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Talmidhon.Kit;

/// <summary>
/// גרסה שפורסמה, מ-version.json. השדות הישנים לא משתנים לעולם: גרסאות שכבר מותקנות קוראות אותם.
/// שדות עם הסיומת i18n הם תוספת לשפות אחרות, ובלעדיהם מוצגת עברית.
/// </summary>
public sealed record AppRelease(
    [property: JsonPropertyName("latest_version")] string? Version,
    [property: JsonPropertyName("download_url")] string? DownloadUrl,
    [property: JsonPropertyName("sha256")] string? Sha256,
    [property: JsonPropertyName("message")] string? Message = null,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("whats_new")] string? WhatsNew = null,
    [property: JsonPropertyName("whats_new_i18n")] IReadOnlyDictionary<string, string?>? WhatsNewI18n = null,
    [property: JsonPropertyName("button_text")] string? ButtonText = null,
    [property: JsonPropertyName("button_url")] string? ButtonUrl = null,
    [property: JsonPropertyName("is_critical")] bool Critical = false,
    [property: JsonPropertyName("rules")] IReadOnlyList<FeedRule>? Rules = null,
    [property: JsonPropertyName("history")] IReadOnlyList<HistoryEntry>? History = null)
{
    private const int MaxHistoryVersions = 5;

    internal static string? Localized(string? hebrew, IReadOnlyDictionary<string, string?>? others, string language) =>
        others is not null && others.TryGetValue(language, out var own) && !string.IsNullOrWhiteSpace(own) ? own : hebrew;

    /// <summary>כל מה שהתחדש מאז הגרסה המותקנת, מהחדש לישן. null כשאין היסטוריה.</summary>
    private string? NotesSince(Version installed, Texts texts)
    {
        var newer = (History ?? [])
            .Select(h => (Ok: Versions.TryParse(h.Version, out var v), Number: v, Label: h.Version, Text: Localized(h.Text, h.TextI18n, texts.Language)))
            .Where(h => h.Ok && h.Number > installed && !string.IsNullOrWhiteSpace(h.Text))
            .OrderByDescending(h => h.Number).Take(MaxHistoryVersions).ToList();
        if (newer.Count == 0) return null;
        return newer.Count == 1 ? newer[0].Text
            : string.Join("\n\n", newer.Select(h => texts.Get("kit.version", ("version", $"\u2066{h.Label}\u2069")) + "\n" + h.Text));
    }

    /// <summary>הטקסטים של ההודעה לפי הגרסה המותקנת והשפה. מה שיורד ומאומת לא משתנה כאן לעולם.</summary>
    public AppRelease For(Version installed, Texts texts)
    {
        installed = Versions.Normalize(installed);
        var rule = Rules?.FirstOrDefault(r => r.Matches(installed));
        string? Fill(string? own, string? general) =>
            (string.IsNullOrWhiteSpace(own) ? general : own)?.Replace("{latest_version}", Version?.TrimStart('v'));
        return this with
        {
            Title = Fill(rule?.Title, Title),
            Message = Fill(rule?.Message, Message),
            WhatsNew = Fill(rule?.WhatsNew, NotesSince(installed, texts) ?? Localized(WhatsNew, WhatsNewI18n, texts.Language)),
            ButtonText = Fill(rule?.ButtonText, ButtonText),
            ButtonUrl = Fill(rule?.ButtonUrl, ButtonUrl),
            Critical = rule?.Critical ?? Critical
        };
    }

    /// <summary>כפתור נוסף, רק כשיש לו כיתוב וכתובת מאובטחת.</summary>
    [JsonIgnore]
    public Uri? Link => !string.IsNullOrWhiteSpace(ButtonText) && Uri.TryCreate(ButtonUrl, UriKind.Absolute, out var uri) && uri.Scheme == "https" ? uri : null;
}

public sealed record HistoryEntry(
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("text_i18n")] IReadOnlyDictionary<string, string?>? TextI18n = null);

/// <summary>טקסטים שונים לטווח של גרסאות מותקנות. גבול ריק פתוח.</summary>
public sealed record FeedRule(
    [property: JsonPropertyName("min_version")] string? MinVersion = null,
    [property: JsonPropertyName("max_version")] string? MaxVersion = null,
    [property: JsonPropertyName("is_critical")] bool? Critical = null,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("message")] string? Message = null,
    [property: JsonPropertyName("whats_new")] string? WhatsNew = null,
    [property: JsonPropertyName("button_text")] string? ButtonText = null,
    [property: JsonPropertyName("button_url")] string? ButtonUrl = null)
{
    // גבול שלא ניתן לקרוא לא מתאים לאף אחד, כדי ששגיאת הקלדה לא תגיע לכולם
    public bool Matches(Version installed) =>
        (string.IsNullOrWhiteSpace(MinVersion) || (Versions.TryParse(MinVersion, out var min) && installed >= min)) &&
        (string.IsNullOrWhiteSpace(MaxVersion) || (Versions.TryParse(MaxVersion, out var max) && installed <= max));
}

public sealed record FolderManifest(string Version, Dictionary<string, string> Files);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppRelease))]
[JsonSerializable(typeof(FolderManifest))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public sealed partial class KitJson : JsonSerializerContext;
