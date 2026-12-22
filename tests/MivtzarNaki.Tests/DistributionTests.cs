using System.Net;
using System.Text.Json;
using MivtzarNaki.Core;
using MivtzarNaki.Windows;
using Xunit;

namespace MivtzarNaki.Tests;

/// <summary>How the program uses the shared kit. The kit's own rules are tested in the kit.</summary>
public sealed class DistributionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "live-feed-fixture-" + Guid.NewGuid().ToString("N"));
    public DistributionTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    private static string Feed(string version) => $$"""{"latest_version":"{{version}}","download_url":"https://github.com/talmidhon/MivtzarNaki/releases/download/v{{version}}/MivtzarNaki.exe","sha256":"{{new string('A', 64)}}","message":""}""";
    private static HttpResponseMessage Answer(HttpRequestMessage r, string? text) => new(text is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { RequestMessage = r, Content = new StringContent(text ?? "") };
    private UpdateSession Session(Func<string, string?> web) => new(new HttpClient(new Handler(r => Answer(r, web(r.RequestUri!.AbsoluteUri)))), root);

    [Fact]
    public void AddressesInstalledCopiesDependOnDoNotChange()
    {
        Assert.Equal("https://raw.githubusercontent.com/talmidhon/MivtzarNaki/main/version.json", AppIdentity.App.GitHubFeed);
        Assert.Equal("https://gitlab.com/talmidhon/MivtzarNaki/-/raw/main/version.gitlab.json", AppIdentity.App.GitLabFeed);
        Assert.Equal("MivtzarNaki.next.exe", new FolderPackage(AppIdentity.App).Candidate);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, 1)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 3)]
    public async Task MissingFeedOrUnavailableGithubDoesNotClaimCurrent(HttpStatusCode code, int attempts)
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(r => { Interlocked.Increment(ref calls); return new(code) { RequestMessage = r }; }));
        using var session = new UpdateSession(http, root);
        await session.CheckNetworkAsync(default);
        Assert.Null(session.NewApp);
        Assert.Contains("לא ניתן", session.AppMessage);
        // Microsoft, GitHub and the GitLab backup each fail with bounded attempts.
        Assert.Equal(attempts * 3, calls);
        Assert.Empty(Directory.GetDirectories(root, ".updates"));
        await Assert.ThrowsAsync<KitException>(() => session.UpdateAppAsync(null, default));
    }

    [Fact]
    public async Task SettingsOfTheOldVersionAreKeptAndNewChoicesStartOff()
    {
        Directory.CreateDirectory(Path.Combine(root, "Data"));
        File.WriteAllText(Path.Combine(root, "Data", "settings.json"), """{"Theme":"Dark","UpdateFeed":"https://raw.githubusercontent.com/someone/else/main/version.json"}""");
        var asked = new List<string>();
        using var session = Session(url => { lock (asked) asked.Add(url); return url == AppIdentity.App.GitHubFeed ? Feed("0.0.1") : null; });
        Assert.Equal(new AppSettings("Dark"), session.Settings);
        await session.CheckNetworkAsync(default);
        Assert.Null(session.NewApp);
        Assert.Contains("מעודכן", session.AppMessage);
        // An update never comes from an address written in a file on the USB, and a trial version only for those who joined.
        Assert.DoesNotContain(asked, url => url.Contains("someone") || url == AppIdentity.App.BetaFeed);
    }

    [Fact]
    public async Task JoiningOffersTheTrialVersionAndLeavingWithdrawsIt()
    {
        using var session = Session(url => url == AppIdentity.App.GitHubFeed ? Feed("0.0.1") : url == AppIdentity.App.BetaFeed ? Feed("99.0.0.7") : null);
        session.Change(session.Settings with { Beta = true });
        await session.CheckNetworkAsync(default);
        Assert.Equal("99.0.0.7", session.NewApp?.Version);
        session.Change(session.Settings with { Beta = false });
        await session.CheckNetworkAsync(default);
        Assert.Null(session.NewApp);
    }

    [Fact]
    public void ChoicesAreSavedAndDebugModeEnds()
    {
        var chosen = new AppSettings("Dark", true, true, DebugMode.Until(DateTimeOffset.Now), "1.2.3");
        using (var session = Session(_ => null)) { session.Change(chosen); Assert.True(session.Log.Detailed); }
        using (var session = Session(_ => null))
        {
            Assert.Equal(chosen, session.Settings);
            Assert.True(session.Log.Detailed);
            session.Settings = chosen with { DebugUntil = DateTimeOffset.Now.AddMinutes(-1) };
            session.ApplySettings();
            Assert.False(session.Log.Detailed);
        }
    }

    [Fact]
    public async Task ReportHoldsTheStateAndTheLogWithoutTheFolder()
    {
        using var session = Session(_ => null);
        await session.CheckNetworkAsync(default);
        session.Log.Write(root);
        var path = session.CreateReport();
        var text = File.ReadAllText(path);
        Assert.Equal("MivtzarNaki-report.txt", Path.GetFileName(path));
        Assert.Contains("Settings: auto False", text);
        Assert.Contains("diagnostic.log", text);
        Assert.Contains("<app>", text);
        Assert.DoesNotContain(root, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EveryTextInTheCodeExists()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "../../../../../src");
        var used = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml"))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), @"(?:Say\(""|Word Key=)([\w.]+)")).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(used.Count > 80);
        Assert.DoesNotContain(used, key => Texts.Say(key) == key);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(send(request)); }
}
