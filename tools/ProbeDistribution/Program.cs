using System.Text.Json;
using MivtzarNaki.Core;

using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
http.DefaultRequestHeaders.UserAgent.ParseAdd("MivtzarNaki-release-verification");
async Task<AppRelease?> Offer(Version installed)
{
    var service = new UpdateService(http, KitIdentity.For(installed), (what, error) => Console.Error.WriteLine($"{what}: {error.Message}"));
    var release = await service.CheckAsync(default);
    return service.Failed ? throw new InvalidDataException("No source answered") : release;
}
var release = await Offer(new(0, 1, 0)) ?? throw new InvalidDataException("No update for real baseline");
if (await Offer(Version.Parse(release.Version!)) is not null) throw new InvalidDataException("Same version offered");
if (await Offer(new(99, 0, 0)) is not null) throw new InvalidDataException("Downgrade offered");
Console.WriteLine(JsonSerializer.Serialize(new { release.Version, release.DownloadUrl, release.Sha256, SameVersionBlocked = true, DowngradeBlocked = true }));
