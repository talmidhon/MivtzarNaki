using MivtzarNaki.Core;

namespace MivtzarNaki.Windows;

public sealed class UpdateSession : IDisposable
{
    private readonly HttpClient _http;
    private readonly IPayloadVerifier _verifier;
    private readonly MicrosoftCatalog _catalog;
    private readonly ResumableDownloader _downloader;
    private readonly PayloadStore _store;
    private readonly PayloadStore _deltaStore;
    private Payload? _full, _delta;
    private RemotePayload? _remoteDelta;
    private readonly IDefenderOperations _defender;
    private readonly SemaphoreSlim _networkGate = new(1, 1);
    private bool _offlineLogged;
    /// <summary>Replaceable so tests need no real adapter.</summary>
    public Func<bool> NetworkAvailable { get; set; } = NetworkProbe.HasConnection;
    public string? LocalError { get; private set; }
    public RemotePayload? LastRemote { get; private set; }
    public DateTimeOffset? LastCheck { get; private set; }
    public string AppMessage { get; private set; } = Say("app.checking");
    public PortableEnvironment Environment { get; }
    public LogFile Log { get; }
    public AppSettings Settings { get; set; }
    public DefenderStatus Computer { get; private set; } = new(null, null, Say("checking"));
    public Payload? Local { get; private set; }
    public RemotePayload? Remote { get; private set; }
    public AppRelease? NewApp { get; private set; }
    private readonly UpdateService _updates;
    private readonly PortableUpdate _replacement;
    public string NetworkMessage { get; private set; } = Say("network.checking");
    public static Version AppVersion => AppIdentity.Version;
    public bool CanDownload => Remote is not null && UpdatePolicy.NeedsDownload(Local, Remote);
    public bool CanInstall => UpdatePolicy.CanInstall(Local, Computer);
    /// <summary>What pressing download will cost; once up to date, what is saved.</summary>
    public long? DownloadSize => CanDownload ? _remoteDelta?.Size ?? Remote!.Size : _full is null ? Remote?.Size : _full.Size + (_delta?.Size ?? 0);

    public UpdateSession(HttpClient? http = null, string? root = null, IPayloadVerifier? verifier = null, IDefenderOperations? defender = null)
    {
        _verifier = verifier ?? new MicrosoftSignatureVerifier();
        Environment = new(root);
        Log = new(Path.Combine(Environment.Data, "diagnostic.log"), AppIdentity.App, Environment.Root);
        Settings = Environment.LoadSettings();
        _http = http ?? new HttpClient(new NetTrace(Log, new HttpClientHandler())) { Timeout = Timeout.InfiniteTimeSpan };
        _updates = new(_http, AppIdentity.App, Log.Write);
        _replacement = new(AppIdentity.App, Log.Write);
        ApplySettings();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"MivtzarNaki/{AppVersion}");
        _catalog = new(_http);
        _downloader = new(_http);
        _store = new(Environment.Payloads, _verifier);
        _deltaStore = new(Environment.Payloads, _verifier, PayloadStore.DeltaName, "delta.json");
        _defender = defender ?? new DefenderSystem(new MicrosoftSignatureVerifier());
    }
    /// <summary>Rereads only Defender's version, which may change while the window is open. True when it did.</summary>
    public async Task<bool> ReadComputerAsync(CancellationToken token)
    {
        var current = await Task.Run(_defender.ReadStatus, token);
        if (current == Computer) return false;
        Computer = current;
        Log.Write($"Defender במחשב השתנה: גרסה {current.Version?.ToString() ?? "לא ידועה"}. {current.Detail}");
        return true;
    }
    public async Task ReadLocalAsync(CancellationToken token)
    {
        Computer = await Task.Run(_defender.ReadStatus, token);
        Log.Write($"Defender במחשב: גרסה {Computer.Version?.ToString() ?? "לא ידועה"}, פועל: {Computer.Running switch { true => "כן", false => "לא", _ => "לא ידוע" }}. {Computer.Detail}");
        _full = _delta = Local = null;
        LocalError = null;
        try { _full = await _store.ReadAsync(token); }
        catch (Exception ex) when (ex is not OperationCanceledException) { LocalError = Say("saved.damaged"); Log.Write(LocalError, ex); }
        if (_full is not null)
            try { _delta = await _deltaStore.ReadAsync(token); }
            // The full package still works without it; the next download replaces it.
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("העדכון החלקי השמור פגום.", ex); }
        Combine();
    }
    // A small package counts only when it is newer than the full one and built on its base.
    private void Combine()
    {
        if (_full is null || _delta is not null && (!UpdatePolicy.SameBase(_full.Version, _delta.Version) || _delta.Version <= _full.Version)) _delta = null;
        Local = _delta ?? _full;
    }
    private async Task<RemotePayload?> CheckDeltaAsync(CancellationToken token)
    {
        if (!CanDownload || UpdatePolicy.NeedsFull(_full, Remote!)) return null;
        try { return await _catalog.CheckDeltaAsync(Remote!, token); }
        catch (Exception ex) when (!token.IsCancellationRequested) { Log.Write("העדכון החלקי לא זמין; תורד החבילה המלאה.", ex); return null; }
    }
    public async Task CheckNetworkAsync(CancellationToken token)
    {
        if (!await _networkGate.WaitAsync(0, token)) return;
        try
        {
        ApplySettings();
        Remote = null;
        _remoteDelta = null;
        if (!NetworkAvailable())
        {
            // No adapter is up: nothing to try, and nothing to repeat in the log.
            NewApp = null;
            AppMessage = Say("app.checkFailed");
            NetworkMessage = Say("network.none");
            if (!_offlineLogged) { Log.Write("אין חיבור לרשת; לא נבדק מול Microsoft."); _offlineLogged = true; }
            return;
        }
        _offlineLogged = false;
        var appCheck = CheckAppAsync(token);
        try
        {
            Remote = await _catalog.CheckAsync(token);
            _remoteDelta = await CheckDeltaAsync(token);
            LastRemote = Remote;
            LastCheck = DateTimeOffset.Now;
            NetworkMessage = Say("network.last", ("time", DateTime.Now.ToString("HH:mm")));
            Log.Write(Remote.Version is null ? "שרת ההורדה זמין; מספר הגרסה לא זוהה." : $"גרסה ב־Microsoft: {Remote.Version}");
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            NetworkMessage = ex switch
            {
                BlockedByFilterException => Say("network.blocked"),
                WebPageInsteadOfFileException => Say("network.page"),
                _ => Say("network.failed")
            };
            Log.Write(NetworkMessage, ex);
        }
        await appCheck;
        token.ThrowIfCancellationRequested();
        }
        finally { _networkGate.Release(); }
    }
    private async Task CheckAppAsync(CancellationToken token)
    {
        NewApp = null;
        NewApp = await _updates.CheckAsync(token);
        AppMessage = _updates.Failed ? Say("app.checkFailed") : NewApp is null ? Say("app.current") : Say("app.available");
    }
    public async Task PrepareAsync(IProgress<TransferProgress> progress, CancellationToken token)
    {
        Remote = await _catalog.CheckAsync(token);
        if (Remote.Version is null) throw new InvalidOperationException(Say("download.unknown"));
        if (!CanDownload) { Log.Write("הקובץ על ה־USB כבר מעודכן מול Microsoft."); return; }
        _remoteDelta = await CheckDeltaAsync(token);
        var target = _remoteDelta ?? Remote;
        var candidate = await _downloader.DownloadAsync(target, Environment.Payloads, progress, token);
        progress.Report(new(0, null, Say("download.verify")));
        try
        {
            if (_remoteDelta is null) _full = await _store.CommitAsync(candidate, Remote.Version, token, Remote.Engine);
            else _delta = await _deltaStore.CommitAsync(candidate, Remote.Version, token, Remote.Engine);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Security.Cryptography.CryptographicException)
        {
            // A complete but invalid transfer must not be reused on the next attempt.
            ResumableDownloader.ClearCompleted(Environment.Payloads);
            throw;
        }
        ResumableDownloader.ClearCompleted(Environment.Payloads);
        Combine();
        LocalError = null;
        Log.Write($"גרסה {Local!.Version} מוכנה ב־USB. אפשר להעביר את ההתקן.");
    }
    public async Task InstallAsync(bool elevated, CancellationToken token)
    {
        await ReadLocalAsync(token);
        if (!CanInstall) throw new InvalidOperationException(Computer.Detail.Length > 0 ? Computer.Detail : Say("install.nothing"));
        var plan = UpdatePolicy.InstallPlan(Computer.Version!, _full!, _delta, Computer.Engine);
        try { await RunPlanAsync(plan, elevated, token); }
        catch (InvalidOperationException ex) when (_delta is not null && plan.Count == 1 && plan[0] == _delta && _full!.Version > Computer.Version)
        {
            Log.Write("העדכון החלקי לא הספיק; מתקין גם את החבילה המלאה.", ex);
            await RunPlanAsync([_full, _delta], elevated, token);
        }
        Computer = await Task.Run(_defender.ReadStatus);
        if (!UpdatePolicy.ReachedTarget(Computer.Version, Local!.Version)) throw new InvalidOperationException(Say("install.notReached"));
        Log.Write($"ההתקנה אומתה. גרסת המחשב: {Computer.Version}");
    }
    private async Task RunPlanAsync(IReadOnlyList<Payload> plan, bool elevated, CancellationToken token)
    {
        if (elevated) { await _defender.InstallElevatedAsync(plan); return; }
        foreach (var payload in plan) await _defender.InstallAsync(payload, token);
    }
    public async Task StartDefenderAsync()
    {
        if (Computer.Running != false || Local is null || Computer.Version is null || Local.Version <= Computer.Version) throw new InvalidOperationException(Say("defender.noProblem"));
        await _defender.StartServiceAsync();
        Computer = await Task.Run(_defender.ReadStatus);
        Log.Write("בקשת הפעלת שירות Defender הסתיימה. מצב ההגנה נבדק מחדש.");
    }
    /// <summary>Downloads, verifies and hands over to the helper. The program must exit right after.</summary>
    public Task UpdateAppAsync(IProgress<double>? progress, CancellationToken token) =>
        NewApp is null ? throw new KitException("kit.update.none") : _replacement.UpdateAsync(_updates, Environment.Root, progress, token);
    /// <summary>The window is up: confirms a new version to the helper and cleans leftovers. True when the last update was not completed.</summary>
    public Task<bool> OpenedAsync(string[] command, CancellationToken token) => _replacement.OpenedAsync(command, Environment.Root, token);
    /// <summary>Saves a choice from the menu and puts it to work at once.</summary>
    public void Change(AppSettings settings)
    {
        Settings = settings;
        ApplySettings();
        Environment.SaveSettings(settings);
    }
    /// <summary>Also called on every check, so debug mode ends on time in a window that stays open.</summary>
    public void ApplySettings()
    {
        _updates.Beta = Settings.Beta;
        Log.Detailed = DebugMode.IsOn(Settings.DebugUntil, DateTimeOffset.Now);
    }
    /// <summary>One file about the state and the logs. Nothing is sent; the user sends it.</summary>
    public string CreateReport(params (string Name, object? Value)[] window)
    {
        var updates = Path.Combine(Environment.Root, ".updates");
        return FaultReport.Create(Environment.Data, AppIdentity.App, Log,
        [
            ("Defender", $"{Computer.Version} engine {Computer.Engine}, running {Computer.Running}, {Computer.Detail}"),
            ("Saved", _full is null ? LocalError : $"full {_full.Version} engine {_full.Engine}, delta {_delta?.Version}"),
            ("Microsoft", $"{Remote?.Version} (last {LastRemote?.Version} at {LastCheck:yyyy-MM-dd HH:mm})"),
            ("Network", NetworkMessage), ("Update", $"{AppMessage} {NewApp?.Version}"),
            ("Settings", $"auto {Settings.AutoUpdate}, beta {Settings.Beta}, debug until {Settings.DebugUntil:yyyy-MM-dd}, tried {Settings.AutoTried}"),
            ("Data beside the program", !Environment.UsingLocalFallback), .. window
        ], Path.Combine(updates, "update-error.previous.log"), Path.Combine(updates, "update-error.log"));
    }
    public void Dispose() => _http.Dispose();
}
