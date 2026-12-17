using System.Text.Json;
using MivtzarNaki.Core;
using Xunit;

public class FeedTextTests
{
    private static AppRelease Read(string extra) => JsonSerializer.Deserialize(
        $$"""{"latest_version":"1.0.0","download_url":"x","sha256":"y","message":""{{extra}}}""", JsonModels.Default.AppRelease)!;

    [Fact]
    public void FirstMatchingRuleShapesTheBannerForThatVersion()
    {
        var feed = Read(""","title":"general {latest_version}","rules":[{"max_version":"0.9.0","title":"old","is_critical":true},{"min_version":"oops","title":"typo"}]""");
        Assert.Equal("old", feed.For(new Version(0, 9, 0)).Title);
        Assert.True(feed.For(new Version(0, 8, 0)).Critical);
        var newer = feed.For(new Version(0, 9, 5));
        Assert.Equal("general 1.0.0", newer.Title);
        Assert.False(newer.Critical);
    }

    private const string History = ""","whats_new":"last","history":[{"version":"0.10.3","text":"c"},{"version":"0.10.0","text":"b"},{"version":"0.9.1","text":"a"}]""";

    [Fact]
    public void WhatsNewListsEveryReleaseSinceTheInstalledOneNewestFirst()
    {
        var text = Read(History).For(new Version(0, 9, 1)).WhatsNew!;
        Assert.True(text.IndexOf("c") < text.IndexOf("b"));
        Assert.Contains("0.10.3", text);
        Assert.Contains("0.10.0", text);
        Assert.DoesNotContain("0.9.1", text);
    }

    [Fact]
    public void WhatsNewIsPlainTextWhenOnlyOneReleaseIsNewAndFallsBackWithoutHistory()
    {
        Assert.Equal("c", Read(History).For(new Version(0, 10, 0)).WhatsNew);
        Assert.Equal("last", Read(History).For(new Version(0, 10, 3)).WhatsNew);
        Assert.Equal("a", Read(""","whats_new":"a" """).For(new Version(0, 1, 0)).WhatsNew);
    }

    [Fact]
    public void ARuleStillOverridesTheHistory()
    {
        var feed = Read(History + ""","rules":[{"max_version":"0.9.1","whats_new":"rule"}]""");
        Assert.Equal("rule", feed.For(new Version(0, 9, 0)).WhatsNew);
        Assert.Equal("c", feed.For(new Version(0, 10, 0)).WhatsNew);
    }

    [Fact]
    public void OptionalBannerTextsAreReadAndOnlySecureLinksBecomeButtons()
    {
        Assert.Null(Read("").Link);
        var full = Read(""","whats_new":"a","button_text":"b","button_url":"https://example.com/" """);
        Assert.Equal("a", full.WhatsNew);
        Assert.NotNull(full.Link);
        Assert.Null(Read(""","button_text":"b","button_url":"file:///c:/x.exe" """).Link);
    }
}
