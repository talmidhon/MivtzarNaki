using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace MivtzarNaki.Core;

public sealed partial class MicrosoftCatalog(HttpClient http)
{
    public static readonly Uri DownloadUri = new("https://go.microsoft.com/fwlink/?LinkID=121721&clcid=0x409&arch=x64");
    public static readonly Uri VersionUri = new("https://www.microsoft.com/en-us/wdsi/defenderupdates");

    // Each request gets its own wait; the attempt as a whole may take all of them.
    public Task<RemotePayload> CheckAsync(CancellationToken token) => MetadataRetry.RunAsync(CheckOnceAsync, token,
        TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5));

    private async Task<RemotePayload> CheckOnceAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        void Wait() => deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var file = await ProbeAsync(DownloadUri, deadline, Wait);
        // The address the download link leads to names the very file that would be downloaded; the page is only a fallback.
        if (ParseVersionedUrl(file.Uri) is var (urlVersion, urlEngine)) return file with { Version = urlVersion, Engine = urlEngine };
        Wait();
        using var versionResponse = await http.GetAsync(VersionUri, deadline.Token);
        EnsureMicrosoft(versionResponse.RequestMessage?.RequestUri ?? VersionUri);
        MetadataRetry.EnsureSuccess(versionResponse);
        var page = await versionResponse.Content.ReadAsStringAsync(deadline.Token);
        return file with { Version = ParseVersion(page), Engine = ParseEngine(page) };
    }

    /// <summary>
    /// The small package on top of the base of the full one, or null when Microsoft has none:
    /// without the exact engine version the server answers with the full package instead.
    /// </summary>
    public async Task<RemotePayload?> CheckDeltaAsync(RemotePayload full, CancellationToken token)
    {
        if (full.Version is null || full.Engine is null) return null;
        var root = $"{full.Version.Major}.{full.Version.Minor}.0.0";
        var address = new Uri($"{DownloadUri.AbsoluteUri}&eng={full.Engine}&avdelta={root}&asdelta={root}");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        void Wait() => deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var file = await ProbeAsync(address, deadline, Wait);
        return file.Uri.AbsolutePath.EndsWith("/mpam-d.exe", StringComparison.OrdinalIgnoreCase)
            ? file with { Version = full.Version, Engine = full.Engine } : null;
    }

    private async Task<RemotePayload> ProbeAsync(Uri address, CancellationTokenSource deadline, Action wait)
    {
        wait();
        using var request = new HttpRequestMessage(HttpMethod.Head, address);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        MetadataRetry.EnsureSuccess(response);
        MetadataRetry.EnsureFile(response);
        var uri = response.RequestMessage?.RequestUri ?? address;
        EnsureMicrosoft(uri);
        var size = response.Content.Headers.ContentLength;
        var etag = response.Headers.ETag is { IsWeak: false } tag ? tag.ToString() : null;
        var modified = response.Content.Headers.LastModified;
        var rangeSupport = false;
        if (size > 0 && (etag is not null || modified is not null))
        {
            wait();
            using var probe = new HttpRequestMessage(HttpMethod.Get, uri);
            probe.Headers.Range = new RangeHeaderValue(0, 0);
            SetValidator(probe, etag, modified);
            using var part = await http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            EnsureMicrosoft(part.RequestMessage?.RequestUri ?? uri);
            MetadataRetry.EnsureSuccess(part);
            var range = part.Content.Headers.ContentRange;
            rangeSupport = part.StatusCode == HttpStatusCode.PartialContent && range?.From == 0 && range.To == 0 && range.Length == size;
        }
        return new(uri, null, size, etag, modified, rangeSupport);
    }

    /// <summary>The package and engine versions in the address of the full package, or null when either is missing.</summary>
    public static (Version Package, Version Engine)? ParseVersionedUrl(Uri uri)
    {
        if (!uri.AbsolutePath.EndsWith("/mpam-fe.exe", StringComparison.OrdinalIgnoreCase)) return null;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        return Version.TryParse(query["packageVersion"], out var package) && package.Major == 1 && package.Revision >= 0
            && Version.TryParse(query["engineVersion"], out var engine) && engine.Revision >= 0 ? (package, engine) : null;
    }
    public static Version? ParseVersion(string html)
    {
        var text = WebUtility.HtmlDecode(Tags().Replace(html, " "));
        var match = VersionPattern().Match(text);
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version) ? version : null;
    }
    public static Version? ParseEngine(string html)
    {
        var text = WebUtility.HtmlDecode(Tags().Replace(html, " "));
        var match = EnginePattern().Match(text);
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version) ? version : null;
    }
    public static void SetValidator(HttpRequestMessage request, string? etag, DateTimeOffset? modified)
    {
        if (etag is not null) request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(etag));
        else if (modified is not null) request.Headers.IfRange = new RangeConditionHeaderValue(modified.Value);
    }
    public static void EnsureMicrosoft(Uri uri)
    {
        if (uri.Scheme != "https" || !(uri.IdnHost.Equals("microsoft.com", StringComparison.OrdinalIgnoreCase) || uri.IdnHost.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("כתובת ההורדה אינה כתובת מאושרת של Microsoft.");
    }
    [GeneratedRegex("<[^>]+>")] private static partial Regex Tags();
    [GeneratedRegex(@"Latest security intelligence update[\s\S]*?\bVersion\s*:\s*(\d+\.\d+\.\d+\.\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionPattern();
    [GeneratedRegex(@"Latest security intelligence update[\s\S]*?\bEngine Version\s*:\s*(\d+\.\d+\.\d+\.\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex EnginePattern();
}
