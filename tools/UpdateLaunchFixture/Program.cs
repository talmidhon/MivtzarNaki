using System.Net;
using MivtzarNaki.Core;
using MivtzarNaki.Windows;

// Test-only entry point, never delivered. Default is a controlled startup failure.
if (args.FirstOrDefault() == "--apply-update")
{
    var result = await new PortableUpdate(AppIdentity.App).ApplyAsync(args);
    await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(args[3])!, "helper-result.txt"), result.ToString());
    return result;
}
if (args is not ["--exercise-update", var archive, var expectedHash]) return 23;
using var session = new UpdateSession(new HttpClient(new FixtureHttp(archive, expectedHash)));
await session.CheckNetworkAsync(default);
await session.UpdateAppAsync(null, default);
// Regression: the helper must not validate App while its parent still owns a file.
using (var parentLock = new FileStream(Path.Combine(session.Environment.Root, "App", FolderPackage.ManifestName), FileMode.Open, FileAccess.Read, FileShare.None))
    await Task.Delay(2000);
await File.WriteAllTextAsync(Path.Combine(session.Environment.Data, "session-result.txt"), "UpdateAppAsync returned; parent exiting");
return 0;

sealed class FixtureHttp(string archive, string hash) : HttpMessageHandler
{
    private Stream Feed(string text)
    {
        var path = Path.Combine(Path.GetDirectoryName(archive)!, "feed-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, text);
        return File.OpenRead(path);
    }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // No external requests, no Defender reads or operations.
        HttpContent? content = request.RequestUri?.Host switch
        {
            "raw.githubusercontent.com" => new FixtureContent(Feed($$"""{"latest_version":"99.0.0","download_url":"https://github.com/talmidhon/MivtzarNaki/releases/download/v99.0.0/MivtzarNaki.exe","sha256":"{{hash}}","message":"fixture"}""")),
            "github.com" => new FixtureContent(File.OpenRead(archive)),
            _ => null
        };
        return Task.FromResult(new HttpResponseMessage(content is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { RequestMessage = request, Content = content });
    }
}

/// <summary>The delivered runtime is trimmed and has no StringContent or StreamContent.</summary>
sealed class FixtureContent(Stream source) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => source.CopyToAsync(stream);
    protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(source);
    protected override bool TryComputeLength(out long length) { length = source.Length; return true; }
    protected override void Dispose(bool disposing) { if (disposing) source.Dispose(); base.Dispose(disposing); }
}
