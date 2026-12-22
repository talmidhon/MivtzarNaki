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
/// <param name="AutoTried">The version that was already installed by itself once; see <see cref="AutoUpdate"/>.</param>
public sealed record AppSettings(string Theme = "Default", bool AutoUpdate = false, bool Beta = false, DateTimeOffset? DebugUntil = null, string? AutoTried = null);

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
[JsonSerializable(typeof(AppSettings))]
public partial class JsonModels : JsonSerializerContext;
