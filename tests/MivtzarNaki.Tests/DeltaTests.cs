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
    public void OlderEngineGoesStraightToTheFullPackage()
    {
        var full = Package("full", "1.5.10.0"); var delta = Package("delta", "1.5.20.0");
        var onBase = new Version(1, 5, 1, 0);
        Assert.Equal([full, delta], UpdatePolicy.InstallPlan(onBase, full, delta, new Version(1, 1, 0, 9)));
        Assert.Equal([delta], UpdatePolicy.InstallPlan(onBase, full, delta, new Version(1, 1, 1, 1)));
        Assert.Equal([delta], UpdatePolicy.InstallPlan(onBase, full, delta, new Version(1, 2, 0, 0)));
        // Unknown engine, a package saved without one, or a full package that is not newer than the computer: as before.
        Assert.Equal([delta], UpdatePolicy.InstallPlan(onBase, full, delta, null));
        Assert.Equal([delta], UpdatePolicy.InstallPlan(onBase, full with { Engine = null }, delta, new Version(1, 1, 0, 9)));
        Assert.Equal([delta], UpdatePolicy.InstallPlan(new(1, 5, 15, 0), full, delta, new Version(1, 1, 0, 9)));
    }

    [Theory]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.Running, true)]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.Stopped, false)]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.StartPending, null)]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.StopPending, null)]
    public void ServiceComingUpOrGoingDownIsNeitherRunningNorStopped(System.ServiceProcess.ServiceControllerStatus status, bool? running) =>
        Assert.Equal(running, MivtzarNaki.Windows.DefenderSystem.ServiceRunning(status));

    [Theory]
    [InlineData("mpam-fe.exe", "AntiMalware Definition Update", true)]
    [InlineData("mpam-d.exe", "AntiMalware Definition Update", true)]
    [InlineData("mpam-d.exe", "something new", true)]
    [InlineData("renamed.exe", "AntiMalware Definition Update", true)]
    [InlineData("MsMpEng.exe", "Antimalware Service Executable", false)]
    [InlineData("mpam-other.exe", "Microsoft tool", false)]
    [InlineData(null, null, false)]
    public void OnlyDefenderUpdatePackagesPassTheContentCheck(string? original, string? description, bool allowed) =>
        Assert.Equal(allowed, MivtzarNaki.Windows.MicrosoftSignatureVerifier.IsDefenderPackage(original, description));

    [Fact]
    public void ReadsEngineFromMicrosoftPage() => Assert.Equal(new Version(1, 1, 26110, 6),
        MicrosoftCatalog.ParseEngine("<h2>Latest security intelligence update</h2> Version: <span>1.465.81.0</span> Engine Version: <span>1.1.26110.6</span>"));
}
