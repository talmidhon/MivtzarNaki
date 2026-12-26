using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MivtzarNaki.Core;
using MivtzarNaki.Windows;

namespace MivtzarNaki.App;

public sealed partial class MainWindow : Window, IShellHost
{
    private readonly UpdateSession _session = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly DispatcherTimer _contrastTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _highContrast = RTLHelper.HighContrast;
    private CancellationTokenSource? _operation;
    private bool _busy, _installing, _closed, _checking, _localLoading, _offline;
    private int _failures;
    private string? _fixture = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--ui-fixture="))?.Split('=')[1];
    public MainWindow()
    {
        InitializeComponent();
        var small = Environment.GetCommandLineArgs().Contains("--small-window");
        var version = Say("footer.version", ("version", AppIdentity.DisplayVersion));
        if (small) Shell.Attach(this, this, version, 440, 520, 0, 0); else Shell.Attach(this, this, version);
        Shell.Problem.IsClosable = false;
        // Keep the area under the card free of empty lines.
        StatusText.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => StatusText.Visibility = StatusText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible);
        Progress.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) => Progress.Visibility = Progress.Opacity > 0 ? Visibility.Visible : Visibility.Collapsed);
        Shell.KeyDown += async (_, args) =>
        {
            if (_fixture is null) return;
            if (args.Key == global::Windows.System.VirtualKey.F6)
            {
                string[] states = ["loading", "missing", "success", "offline", "failure", "progress", "notrunning", "appupdate"];
                _fixture = states[(Array.IndexOf(states, _fixture) + 1) % states.Length]; Render(); args.Handled = true;
            }
            if (args.Key == global::Windows.System.VirtualKey.F9) { args.Handled = true; await Shell.ConfirmAsync("בדיקת דיאלוג — ללא פעולת מערכת", "שירות Defender אינו פועל. זהו דיאלוג בדיקה בלבד; לחיצה לא תשנה את המחשב.", "בדיקה בלבד"); }
        };
        LocationText.Text = _session.Environment.Payloads;
        Shell.ActualThemeChanged += (_, _) => Render();
        _contrastTimer.Tick += (_, _) => { var current = RTLHelper.HighContrast; if (current != _highContrast) { _highContrast = current; Render(); } };
        _contrastTimer.Start();
        Shell.Loaded += OnLoaded;
        AppWindow.Closing += (_, args) =>
        {
            if (_installing) { args.Cancel = true; StatusText.Text = Say("busy"); return; }
            _operation?.Cancel();
        };
        // A connection coming back is checked at once, so no polling is needed while there is none.
        System.Net.NetworkInformation.NetworkAvailabilityChangedEventHandler networkChanged = (_, e) =>
        {
            if (e.IsAvailable) DispatcherQueue.TryEnqueue(async () => { if (!_closed && _offline && _timer.IsEnabled && !_busy && !_checking) await RefreshAsync(false); });
        };
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += networkChanged;
        Closed += (_, _) => { _closed = true; _timer.Stop(); _contrastTimer.Stop(); _lifetime.Cancel(); System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= networkChanged; };
        // Coming back to the window: Defender may have changed meanwhile. No network and no rehashing.
        Activated += async (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated || !_timer.IsEnabled || _busy || _checking || _fixture is not null) return;
            try { if (await _session.ReadComputerAsync(_lifetime.Token) && !_closed) Render(); }
            catch (OperationCanceledException) when (_closed) { }
            catch (Exception ex) { _session.Log.Write("קריאת מצב Defender נכשלה.", ex); }
        };
        _timer.Tick += async (_, _) => { if (!_busy && !_checking) await RefreshAsync(false); };
    }
    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Shell.Loaded -= OnLoaded;
        var command = Environment.GetCommandLineArgs();
        // Acknowledged on actual load, without waiting for a network connection.
        var notCompleted = await _session.OpenedAsync(command, _lifetime.Token);
        if (_fixture is not null)
        {
            RenderFixture();
            if (command.Contains("--smoke-test")) await CompleteSmokeAsync();
            return;
        }
        await RefreshAsync(true);
        if (_closed) return;
        _timer.Start();
        // Only if the newer version is still not installed.
        if (notCompleted && _session.NewApp is not null) ShowProblem(Say("kit.update.notCompleted"));
        // The first check ended before the timer started, so an automatic update waits until here.
        await Shell.OfferAsync(_session.NewApp);
        if (command.Contains("--smoke-test"))
        {
            await CompleteSmokeAsync();
        }
    }
    private async Task CompleteSmokeAsync()
    {
        await Task.Delay(500);
        await File.WriteAllTextAsync(Path.Combine(_session.Environment.Data, "smoke-test.txt"), $"UI loaded\nPC={ComputerVersion.Text}\nUSB={UsbVersion.Text}\nServer={ServerVersion.Text}\nRoot={_session.Environment.Root}\nElevated={DefenderSystem.IsAdministrator()}\nRTL={Shell.ContentDirection}\nScale={Shell.XamlRoot.RasterizationScale}\nTheme={Shell.ActualTheme}\nViewportTheme={Shell.BackgroundTheme}\nFixture={_fixture ?? "none"}\nComputerStatus={ComputerStatus.Text}\nUsbStatus={UsbStatus.Text}\nWindow={AppWindow.Size.Width}x{AppWindow.Size.Height}");
        if (_fixture is not null && Environment.GetCommandLineArgs().Contains("--update-shutdown-fixture")) Shell.ExitForUpdate();
        else Close();
    }
    private async Task RefreshAsync(bool local)
    {
        if (_checking || _busy || _fixture is not null) return;
        _checking = true;
        try
        {
            var network = _session.CheckNetworkAsync(_lifetime.Token);
            try
            {
                if (local)
                {
                    _localLoading = true; Render();
                    await _session.ReadLocalAsync(_lifetime.Token);
                }
            }
            finally { _localLoading = false; Render(); }
            await network;
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { if (!_closed) ShowProblem(Say("read.failed")); _session.Log.Write("בדיקה נכשלה", ex); }
        finally
        {
            _checking = false;
            _offline = _session.Remote is null;
            // After a failure the wait grows: 30 seconds, 2 minutes, then 10. Success returns to 15 minutes.
            _failures = _session.Remote is null ? _failures + 1 : 0;
            if (!_closed) { _timer.Interval = TimeSpan.FromSeconds(_failures == 0 ? 900 : _failures == 1 ? 30 : _failures == 2 ? 120 : 600); Render(); }
        }
        if (!_closed) await Shell.OfferAsync(_session.NewApp);
    }

    // What the shared window needs to know about this program.
    LogFile IShellHost.Log => _session.Log;
    MenuChoices IShellHost.Choices => new(_session.Settings.AutoUpdate, _session.Settings.Beta, _session.Settings.DebugUntil, _session.Settings.AutoTried);
    bool IShellHost.Busy => _busy || _checking || _localLoading || _fixture is not null || !_timer.IsEnabled;
    bool IShellHost.Save(MenuChoices choices)
    {
        var before = _session.Settings;
        try { _session.Change(before with { AutoUpdate = choices.AutoUpdate, Beta = choices.Beta, DebugUntil = choices.DebugUntil, AutoTried = choices.AutoTried }); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _session.Settings = before; _session.ApplySettings();
            _session.Log.Write("שמירת ההגדרות נכשלה.", ex);
            return false;
        }
    }
    async Task IShellHost.RefreshAsync()
    {
        _offline = false; // Show loading again while checking.
        await RefreshAsync(true);
    }
    async Task<AppRelease?> IShellHost.FindUpdateAsync(CancellationToken token)
    {
        // A check in progress may still use the previous choice.
        while (_checking) await Task.Delay(200, token);
        await RefreshAsync(false);
        return _session.NewApp;
    }
    // Users pay for data: say how much before they press.
    async Task<string?> IShellHost.DescribeUpdateAsync(AppRelease release, CancellationToken token)
    {
        if (_fixture is not null) return null;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        using var request = new HttpRequestMessage(HttpMethod.Head, release.DownloadUrl);
        using var response = await http.SendAsync(request, token);
        return response.IsSuccessStatusCode && response.Content.Headers.ContentLength is > 0 and var length ? Size(length) : null;
    }
    void IShellHost.OnUpdating(bool started) { _busy = started; Render(); }
    Task IShellHost.InstallUpdateAsync(IProgress<double> progress, CancellationToken token) => _session.UpdateAppAsync(progress, token);
    string IShellHost.CreateReport() => _session.CreateReport();

    private async Task RunAsync(Func<CancellationToken, Task> action, bool installing = false)
    {
        if (_busy || _localLoading || _fixture is not null) return;
        _busy = true; _installing = installing;
        _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        Progress.Opacity = 1; Progress.IsIndeterminate = true;
        StatusText.Foreground = Brush(StatusTone.Action);
        Render();
        try { await action(_operation.Token); StatusText.Text = ""; }
        catch (OperationCanceledException) when (_closed) { }
        catch (OperationCanceledException) { StatusText.Text = ""; }
        catch (Exception ex) { if (!_closed) ShowProblem(Say("action.failed", ("reason", FriendlyError(ex)))); _session.Log.Write("הפעולה נכשלה", ex); }
        finally
        {
            _busy = _installing = false;
            _operation.Dispose(); _operation = null;
            if (!_closed) { Progress.Opacity = 0; Render(); }
        }
    }
    private static string FriendlyError(Exception ex) => ex switch
    {
        KitException => ex.Message,
        HttpRequestException => Say("error.server"),
        UnauthorizedAccessException => Say("error.access"),
        IOException => Say("error.files"),
        System.Security.Cryptography.CryptographicException => Say("error.signature"),
        _ => ex.Message
    };
    private Progress<TransferProgress> CreateProgress() => new(p =>
    {
        if (_closed || !_busy) return;
        Progress.IsIndeterminate = p.Total is null; Progress.Value = p.Percent;
        StatusText.Text = p.Total > 0 ? Say("download.amount", ("percent", $"\u2066{p.Percent:0}%\u2069"), ("done", Size(p.Bytes)), ("total", Size(p.Total.Value))) : "";
    });
    private Brush Brush(StatusTone tone) => Look.StateBrush(tone.ToString(), Shell.ActualTheme, _highContrast);
    private void ApplyRows(StatusPresentation view)
    {
        ComputerStatus.Text = view.Computer.Text; ComputerDetail.Text = view.Computer.Detail;
        UsbStatus.Text = view.Usb.Text; UsbDetail.Text = view.Usb.Detail;
        var installed = _fixture is null ? _session.Computer.Updated : new DateTime(2026, 12, 6);
        var waiting = _fixture is null ? _session.Local?.Updated : new DateTime(2026, 12, 13);
        var current = installed is { } pc ? Say("computer.updated", ("date", HebrewDate(pc))) : "";
        var offered = waiting is { } usb ? Say("computer.offered", ("date", HebrewDate(usb))) : Say("computer.offeredPlain");
        ComputerCaption.Text = view.Computer.Action ? (current.Length > 0 ? $"{current}, {offered}" : offered)
            : view.Computer.Tone == StatusTone.Success ? (current.Length > 0 ? current : Say("status.current")) : "";
        ComputerCaption.Visibility = ComputerCaption.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _usbCurrent = view.Usb.Tone == StatusTone.Success;
        ComputerIcon.Foreground = Brush(view.Computer.Tone);
        UsbIcon.Foreground = Brush(view.Usb.Tone);
        // A banner only for a real problem; otherwise the rows say it all.
        Shell.Problem.Title = view.Computer.Text;
        Shell.Problem.IsOpen = view.Computer.Tone == StatusTone.Error;
        static string Glyph(StatusTone tone) => tone switch { StatusTone.Success => "\uE73E", StatusTone.Error => "\uEA39", StatusTone.Attention => "\uE7BA", StatusTone.Action => "\uE895", _ => "\uE946" };
        ComputerIcon.Glyph = Glyph(view.Computer.Tone); UsbIcon.Glyph = Glyph(view.Usb.Tone);
        ToolTipService.SetToolTip(ComputerIcon, view.Computer.Text);
        ToolTipService.SetToolTip(UsbIcon, view.Usb.Text);
        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        ComputerRing.IsActive = view.Computer.Tone == StatusTone.Action; UsbRing.IsActive = view.Usb.Tone == StatusTone.Action;
        ComputerRing.Visibility = Show(ComputerRing.IsActive); UsbRing.Visibility = Show(UsbRing.IsActive);
        ComputerIcon.Visibility = Show(!view.Computer.Action && !ComputerRing.IsActive);
        UsbIcon.Visibility = Show(!view.Usb.Action && !UsbRing.IsActive);
        RetryButton.Visibility = Visibility.Collapsed;
        InstallButton.Visibility = Show(view.Computer.Action && !ComputerRing.IsActive);
        DownloadButton.Visibility = Show(view.Usb.Action && !UsbRing.IsActive);
        // The pressed button itself turns while checking, instead of a ring.
        if (_retrying && _checking)
        {
            UsbRing.IsActive = false;
            UsbRing.Visibility = UsbIcon.Visibility = DownloadButton.Visibility = Visibility.Collapsed;
            RetryButton.Visibility = Visibility.Visible;
        }
    }
    private void Render()
    {
        if (_closed) return;
        if (_fixture is not null) { RenderFixture(); return; }
        var view = StatusPresentation.Create(_session.Computer, _session.Local, _session.Remote, _session.LocalError);
        if (_localLoading) view = view with { Computer = new(Say("computer.reading"), Say("computer.reading.detail"), StatusTone.Action) };
        if (_checking && !_offline) view = view with { Usb = new(Say("server.checking"), Say("server.checking.detail"), StatusTone.Action) };
        // Not read from Microsoft yet: loading until the first check ends, then offline (retried shortly).
        var offline = _offline && _session.Remote is null;
        if (_session.Remote is null) view = view with { Usb = offline ? new(Say("server.offline"), "", StatusTone.Unknown) : new(Say("loading"), "", StatusTone.Action) };
        ApplyRows(view);
        // Without a package on the USB there is nothing to do or know about this computer.
        ComputerCard.Visibility = RowSeparator.Visibility = _session.Local is null ? Visibility.Collapsed : Visibility.Visible;
        ComputerVersion.Text = _session.Computer.Version is { Major: 0 } ? Say("computer.noSignatures") : _session.Computer.Version?.ToString() ?? Say("loading");
        UsbVersion.Text = _session.Local?.Version.ToString() ?? (_localLoading ? Say("loading") : Say("usb.none"));
        ServerVersion.Text = (_session.Remote ?? _session.LastRemote)?.Version?.ToString() ?? Say("loading");
        ShowDownloadSize(_session.Remote is null ? null : _session.DownloadSize, view.Usb.Action);
        ShowFooterVersions(offline);
        if (offline) ShowOffline();
        NetworkDetail.Text = _session.NetworkMessage + (_session.Remote is null && _session.LastCheck is { } last ? "\n" + Say("network.stale", ("time", $"{last:g}")) : "");
        DownloadButton.IsEnabled = !_busy && !_checking && !_localLoading && _session.CanDownload;
        InstallButton.IsEnabled = !_busy && !_localLoading && _session.CanInstall;
        Shell.CanRefresh = !_busy && !_checking;
        CancelButton.Visibility = _busy && !_installing ? Visibility.Visible : Visibility.Collapsed;
        RepairButton.Visibility = _session.Computer.Running == false && _session.Local is not null && _session.Computer.Version is not null && _session.Local.Version > _session.Computer.Version ? Visibility.Visible : Visibility.Collapsed;
        RepairButton.IsEnabled = !_busy && !_localLoading;
    }
    private void RenderFixture()
    {
        var usb = new Payload("fixture", new(1, 2, 3, 4), 1, "");
        var server = new RemotePayload(MicrosoftCatalog.DownloadUri, new(1, 2, 3, 5), 1, null, null, false);
        var view = StatusPresentation.Create(new(new(1, 2, 3, 3), _fixture != "notrunning", ""), _fixture == "missing" ? null : usb, _fixture == "offline" ? null : server, _fixture == "failure" ? "fixture" : null);
        if (_fixture == "success") view = StatusPresentation.Create(new(usb.Version, true, ""), usb, server with { Version = usb.Version });
        if (_fixture == "loading") view = new(new(Say("computer.reading"), "מאמת את החבילה המקומית.", StatusTone.Action), new(Say("server.checking"), "עד שלושה ניסיונות קצרים.", StatusTone.Action));
        if (_fixture == "offline") view = view with { Usb = new(Say("server.offline"), "", StatusTone.Unknown) };
        ApplyRows(view);
        ComputerCard.Visibility = RowSeparator.Visibility = _fixture == "missing" ? Visibility.Collapsed : Visibility.Visible;
        _ = Shell.OfferAsync(_fixture != "appupdate" ? null : new AppRelease("9.9.9", "", "", "", WhatsNew: "תיקון בבדיקת החיבור.", ButtonText: "הסבר מלא", ButtonUrl: "https://github.com/talmidhon/MivtzarNaki",
            History: [new("9.9.9", "תיקון בבדיקת החיבור.\nתאריכים עבריים."), new("9.8.0", "עדכון חלקי: יורדים רק כמה MB."), new("9.7.1", "מצב Defender מתרענן בחזרה לחלון.")]).For(new Version(9, 7, 0), Texts.Current));
        // Preview buttons look active; their handlers do nothing in a preview.
        Shell.CanRefresh = false;
        DownloadButton.IsEnabled = InstallButton.IsEnabled = true;
        RepairButton.Visibility = _fixture == "notrunning" ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = _fixture == "progress" ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = _fixture == "progress" ? "\u206642%\u2069" : _fixture == "failure" ? "הפעולה לא הושלמה. החבילה הקודמת נשמרה." : "";
        StatusText.Foreground = Brush(_fixture == "failure" ? StatusTone.Error : StatusTone.Unknown);
        Progress.Opacity = _fixture is "progress" or "loading" ? 1 : 0;
        Progress.IsIndeterminate = _fixture == "loading"; Progress.Value = 42;
        ComputerVersion.Text = "1.2.3.3"; UsbVersion.Text = "1.2.3.4"; ServerVersion.Text = _fixture is "offline" or "loading" ? Say("loading") : "1.2.3.5";
        if (_fixture == "loading") ComputerVersion.Text = Say("loading");
        ShowDownloadSize(188_000_000, view.Usb.Action);
        ShowFooterVersions(_fixture == "offline");
        if (_fixture == "offline") ShowOffline();
    }
    private bool _usbCurrent;
    private static string HebrewDate(DateTime date)
    {
        var culture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.GetCultureInfo("he-IL").Clone();
        culture.DateTimeFormat.Calendar = new System.Globalization.HebrewCalendar();
        return date.ToString(Say("date.format"), culture);
    }
    private static string Size(long bytes) => $"\u2066{(Math.Floor(bytes / 1048576d * 100) / 100).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} MB\u2069"; // Two digits, cut and never rounded up.
    // Users pay for data: say how much before they press.
    private void ShowDownloadSize(long? bytes, bool offered) =>
        UsbCaption.Text = bytes > 0 && (offered || _usbCurrent) ? Say(offered ? "download.size" : "file.size", ("size", Size(bytes.Value))) : "";
    // Without internet the cloud version means nothing, so it is not shown.
    private void ShowFooterVersions(bool offline)
    {
        FooterComputer.Text = Say("footer.computer", ("version", $"\u2066{ComputerVersion.Text}\u2069"));
        FooterUsb.Text = _session.Local is null && _fixture is null && !_localLoading ? Say("status.none") : Say("footer.saved", ("version", $"\u2066{UsbVersion.Text}\u2069"));
        FooterCloud.Text = Say("footer.microsoft", ("version", $"\u2066{ServerVersion.Text}\u2069"));
        FooterCloud.Visibility = FooterCloudDot.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
    }
    private void ShowOffline()
    {
        UsbIcon.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Visible;
        UsbCaption.Text = Say("server.offline");
    }
    private void ShowProblem(string message) { StatusText.Text = message; StatusText.Foreground = Brush(StatusTone.Error); }
    private bool _retrying;
    private async void Retry_Click(object sender, RoutedEventArgs args)
    {
        if (_retrying) return;
        _retrying = true;
        var stop = Motion.Spin((FrameworkElement)RetryButton.Content);
        // At least one full turn, so a quick answer is still noticed.
        try { await Task.WhenAll(((IShellHost)this).RefreshAsync(), Task.Delay(900)); }
        finally { _retrying = false; stop(); }
    }
    private async void Download_Click(object sender, RoutedEventArgs args) => await RunAsync(async token =>
    {
        await _session.PrepareAsync(CreateProgress(), token);
    });
    private async void Install_Click(object sender, RoutedEventArgs args) => await RunAsync(async token =>
    {
        try { await _session.InstallAsync(false, token); }
        catch (ElevationNeededException)
        {
            if (!await Shell.ConfirmAsync(Say("install.elevate"), Say("install.elevate.detail"), Say("continue"))) return;
            await _session.InstallAsync(true, token);
        }
    }, installing: true);
    private async void Repair_Click(object sender, RoutedEventArgs args)
    {
        if (_busy || _fixture is not null) return;
        await RunAsync(async _ =>
        {
            if (!await Shell.ConfirmAsync(Say("defender.ask"), Say("defender.ask.detail"), Say("defender.enable"))) return;
            await _session.StartDefenderAsync();
        }, installing: true);
    }
    private void Cancel_Click(object sender, RoutedEventArgs args)
    {
        _operation?.Cancel();
        Shell.CancelUpdate();
    }
}
