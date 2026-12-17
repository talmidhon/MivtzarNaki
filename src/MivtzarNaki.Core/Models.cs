using System.Text.Json.Serialization;

namespace MivtzarNaki.Core;

public sealed record RemotePayload(Uri Uri, Version? Version, long? Size, string? ETag, DateTimeOffset? Modified, bool Ranges, Version? Engine = null)
{
    public bool Resumable => Ranges && Size > 0 && (ETag is not null || Modified is not null);
    public string Identity => $"{Uri}|{Size}|{ETag}|{Modified:O}";
}
public sealed record Payload(string Path, Version Version, long Size, string Sha256, DateTime? Updated = null, string? Engine = null);
public sealed record DefenderStatus(Version? Version, bool? Running, string Detail, DateTime? Updated = null, Version? Engine = null);
public sealed record TransferProgress(long Bytes, long? Total, string Message)
{
    public double Percent => Total > 0 ? Math.Clamp(Bytes * 100d / Total.Value, 0, 100) : 0;
}
public sealed record PayloadRecord(string Version, long Size, string Sha256, string? Engine = null);
public sealed record DownloadState(string Identity, int Parts);
public sealed record AppRelease(
    [property: JsonPropertyName("latest_version")] string Version,
    [property: JsonPropertyName("download_url")] string DownloadUrl,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("message")] string Message,
    // Optional texts, edited in version.json to shape the update banner.
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("whats_new")] string? WhatsNew = null,
    [property: JsonPropertyName("button_text")] string? ButtonText = null,
    [property: JsonPropertyName("button_url")] string? ButtonUrl = null,
    [property: JsonPropertyName("is_critical")] bool Critical = false,
    [property: JsonPropertyName("rules")] IReadOnlyList<FeedRule>? Rules = null,
    [property: JsonPropertyName("history")] IReadOnlyList<HistoryEntry>? History = null)
{
    private const int MaxHistoryVersions = 5;
    /// <summary>What changed in every release newer than the installed one, newest first. Null when the feed has no history for it.</summary>
    private string? NotesSince(Version installed)
    {
        var newer = (History ?? [])
            .Select(h => (Ok: System.Version.TryParse(h.Version, out var v), Number: v, h.Text))
            .Where(h => h.Ok && h.Number! > installed && !string.IsNullOrWhiteSpace(h.Text))
            .OrderByDescending(h => h.Number).Take(MaxHistoryVersions).ToList();
        if (newer.Count == 0) return null;
        return newer.Count == 1 ? newer[0].Text : string.Join("\n\n", newer.Select(h => $"גרסה ⁦{h.Number}⁩\n{h.Text}"));
    }
    /// <summary>
    /// The banner texts for the installed version: the first matching rule replaces the fields it sets,
    /// and {latest_version} is filled in. What is downloaded and verified never changes.
    /// </summary>
    public AppRelease For(Version installed)
    {
        var rule = Rules?.FirstOrDefault(r => r.Matches(installed));
        string? Fill(string? own, string? general) =>
            (string.IsNullOrWhiteSpace(own) ? general : own)?.Replace("{latest_version}", Version.TrimStart('v'));
        return this with
        {
            Title = Fill(rule?.Title, Title), Message = Fill(rule?.Message, Message) ?? "", WhatsNew = Fill(rule?.WhatsNew, NotesSince(installed) ?? WhatsNew),
            ButtonText = Fill(rule?.ButtonText, ButtonText), ButtonUrl = Fill(rule?.ButtonUrl, ButtonUrl), Critical = rule?.Critical ?? Critical
        };
    }

    /// <summary>The extra button, only when it has a label and a secure address.</summary>
    [JsonIgnore]
    public Uri? Link => !string.IsNullOrWhiteSpace(ButtonText) && Uri.TryCreate(ButtonUrl, UriKind.Absolute, out var uri) && uri.Scheme == "https" ? uri : null;
}
/// <summary>What one release changed, for the "what's new" of someone who skipped it.</summary>
public sealed record HistoryEntry(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("text")] string Text);
/// <summary>Different banner texts for a range of installed versions. An empty bound is open.</summary>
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
    // A bound that cannot be read matches nothing, so a typo never reaches everyone.
    public bool Matches(Version installed) =>
        (string.IsNullOrWhiteSpace(MinVersion) || (Version.TryParse(MinVersion, out var min) && installed >= min)) &&
        (string.IsNullOrWhiteSpace(MaxVersion) || (Version.TryParse(MaxVersion, out var max) && installed <= max));
}
public sealed record AppSettings(string Theme = "Default", string UpdateFeed = "");

public interface IPayloadVerifier
{
    Task<Payload> VerifyAsync(string path, CancellationToken cancellationToken);
}

public static class UpdatePolicy
{
    public static bool NeedsDownload(Payload? local, RemotePayload remote) => remote.Version is not null && (local is null || remote.Version > local.Version);
    public static bool CanInstall(Payload? local, DefenderStatus status) => local is not null && status.Version is not null && local.Version > status.Version && status.Running == true;
    // Versions that differ only after the second number share the same large base.
    public static bool SameBase(Version first, Version second) => first.Major == second.Major && first.Minor == second.Minor;
    /// <summary>The small package is enough only on top of a saved full one with the same base and engine.</summary>
    public static bool NeedsFull(Payload? full, RemotePayload remote) =>
        full is null || remote.Version is null || remote.Engine is null || !SameBase(full.Version, remote.Version) || full.Engine != remote.Engine.ToString();
    /// <summary>
    /// What to run, in order: the small package alone when the computer already has its base and engine.
    /// An older engine, when the computer reports it, goes straight to the full package so a failed first try costs no second prompt.
    /// </summary>
    public static IReadOnlyList<Payload> InstallPlan(Version computer, Payload full, Payload? delta, Version? computerEngine = null)
    {
        if (delta is null) return [full];
        if (SameBase(computer, delta.Version))
        {
            var needed = Version.TryParse(full.Engine, out var engine) ? engine : null;
            return computerEngine is not null && needed is not null && computerEngine < needed && full.Version > computer ? [full, delta] : [delta];
        }
        return full.Version > computer ? [full, delta] : [full];
    }
    public static bool ReachedTarget(Version? installed, Version target) => installed is not null && installed >= target;
}

[JsonSerializable(typeof(PayloadRecord))]
[JsonSerializable(typeof(DownloadState))]
[JsonSerializable(typeof(AppRelease))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(FolderManifest))]
public partial class JsonModels : JsonSerializerContext;
