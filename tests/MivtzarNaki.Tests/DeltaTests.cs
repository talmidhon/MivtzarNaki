using MivtzarNaki.Core;
using Xunit;

namespace MivtzarNaki.Tests;

public sealed class DeltaTests
{
    private static Payload Package(string name, string version, string? engine = "1.1.1.1") => new(name, Version.Parse(version), 1, "", Engine: engine);
    private static RemotePayload Server(string version, string engine = "1.1.1.1") =>
        new(MicrosoftCatalog.DownloadUri, Version.Parse(version), 1, null, null, false, Version.Parse(engine));

    [Fact]
    public void FullPackageAgainOnlyWhenBaseOrEngineChange()
    {
        var full = Package("full", "1.5.10.0");
        Assert.False(UpdatePolicy.NeedsFull(full, Server("1.5.20.0")));
        Assert.True(UpdatePolicy.NeedsFull(null, Server("1.5.20.0")));
        Assert.True(UpdatePolicy.NeedsFull(full, Server("1.7.1.0")));
        Assert.True(UpdatePolicy.NeedsFull(full, Server("1.5.20.0", "1.1.2.0")));
        // Saved by an earlier version of the app, which did not record the engine.
        Assert.True(UpdatePolicy.NeedsFull(full with { Engine = null }, Server("1.5.20.0")));
    }

    [Fact]
    public void ComputerGetsOnlyWhatItLacks()
    {
        var full = Package("full", "1.5.10.0"); var delta = Package("delta", "1.5.20.0");
        Assert.Equal([delta], UpdatePolicy.InstallPlan(new(1, 5, 1, 0), full, delta));
        Assert.Equal([full, delta], UpdatePolicy.InstallPlan(new(1, 3, 200, 0), full, delta));
        Assert.Equal([full], UpdatePolicy.InstallPlan(new(1, 3, 200, 0), full, null));
    }

    [Fact]
    public void ReadsEngineFromMicrosoftPage() => Assert.Equal(new Version(1, 1, 26110, 6),
        MicrosoftCatalog.ParseEngine("<h2>Latest security intelligence update</h2> Version: <span>1.465.81.0</span> Engine Version: <span>1.1.26110.6</span>"));
}
