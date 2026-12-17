using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MivtzarNaki.Core;
using MivtzarNaki.Windows;

namespace MivtzarNaki.App;

public sealed partial class MainWindow : Window
{
    private readonly UpdateSession _session = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(15) };
    private readonly DispatcherTimer _contrastTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? _announcedApp;
    private bool _highContrast = RTLHelper.HighContrast;
    private CancellationTokenSource? _operation;
    private bool _busy, _installing, _closed, _checking, _localLoading, _offline;
    private int _failures;
    private string? _fixture = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--ui-fixture="))?.Split('=')[1];
    public MainWindow()
    {
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        FooterVersion.Text = $"מבצר נקי גרסה {AppIdentity.DisplayVersion} בטא";
        RTLHelper.Apply(this, Root);
        // Keep the area under the card free of empty lines.
        StatusText.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => StatusText.Visibility = StatusText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible);
        Progress.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (_, _) => Progress.Visibility = Progress.Opacity > 0 ? Visibility.Visible : Visibility.Collapsed);
        AppWindow.Resize(new global::Windows.Graphics.SizeInt32(945, 540));
        if (Environment.GetCommandLineArgs().Contains("--theme=dark")) Root.RequestedTheme = ElementTheme.Dark;
        if (Environment.GetCommandLineArgs().Contains("--theme=light")) Root.RequestedTheme = ElementTheme.Light;
        Viewport.RequestedTheme = Root.RequestedTheme;
        Viewport.KeyDown += async (_, args) =>
        {
            if (_fixture is null) return;
            if (args.Key == global::Windows.System.VirtualKey.F6)
            {
                string[] states = ["loading", "missing", "success", "offline", "failure", "progress", "notrunning", "appupdate"];
                _fixture = states[(Array.IndexOf(states, _fixture) + 1) % states.Length]; Render(); args.Handled = true;
            }
            if (args.Key == global::Windows.System.VirtualKey.F9) { args.Handled = true; await Confirm("בדיקת דיאלוג — ללא פעולת מערכת", "שירות Defender אינו פועל. זהו דיאלוג בדיקה בלבד; לחיצה לא תשנה את המחשב.", "בדיקה בלבד"); }
        };
        if (Environment.GetCommandLineArgs().Contains("--small-window")) AppWindow.Resize(new global::Windows.Graphics.SizeInt32(460, 650));
        LocationText.Text = _session.Environment.Payloads;
        Root.ActualThemeChanged += (_, _) => Render();
        _contrastTimer.Tick += (_, _) => { var current = RTLHelper.HighContrast; if (current != _highContrast) { _highContrast = current; Render(); } };
        _contrastTimer.Start();
        Root.Loaded += Loaded;
        // Keeps the footer at the bottom of the window.
        Viewport.SizeChanged += (_, args) => Root.MinHeight = args.NewSize.Height;
        AppWindow.Closing += (_, args) =>
        {
            if (_installing) { args.Cancel = true; StatusText.Text = "המתן לסיום הפעולה."; return; }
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
    private async void Loaded(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= Loaded;
        var scale = Root.XamlRoot.RasterizationScale;
        var small = Environment.GetCommandLineArgs().Contains("--small-window");
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new global::Windows.Graphics.SizeInt32(Math.Min((int)((small ? 440 : 945) * scale), area.Width - 24), Math.Min((int)((small ? 520 : 540) * scale), area.Height - 24)));
        if (!small && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            // Never small enough to cut the content.
            presenter.PreferredMinimumWidth = Math.Min((int)(700 * scale), area.Width - 24);
            presenter.PreferredMinimumHeight = Math.Min((int)(500 * scale), area.Height - 24);
        }
        Viewport.Focus(FocusState.Programmatic); // No focus frame on a button before the user acts.
        // Acknowledge actual XAML load, without waiting for a network connection.
        var command = Environment.GetCommandLineArgs();
        var ack = Array.IndexOf(command, "--update-ack");
        if (ack >= 0 && ack + 1 < command.Length)
        {
            var path = Path.GetFullPath(command[ack + 1]);
            var allowed = Path.Combine(_session.Environment.Root, ".updates") + Path.DirectorySeparatorChar;
            if (path.StartsWith(allowed, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path).StartsWith("started-"))
            {
                // Appears complete and unlocked, so the helper never meets a half written marker.
                await File.WriteAllTextAsync(path + ".tmp", "UI loaded");
                File.Move(path + ".tmp", path, true);
            }
        }
        if (_fixture is not null)
        {
            RenderFixture();
            if (command.Contains("--smoke-test")) await CompleteSmokeAsync();
            return;
        }
        _ = CleanLeftoversAsync(ack >= 0);
        _ = RemoveDownloadAsync(command);
        await RefreshAsync(true);
        if (_closed) return;
        Viewport.RequestedTheme = Root.RequestedTheme;
        _timer.Start();
        var updateError = Path.Combine(_session.Environment.Root, ".updates", "update-error.log");
        try
        {
            if (File.Exists(updateError))
            {
                // Say it once, and only if the newer version is still not installed.
                if (_session.NewApp is not null) ShowProblem("העדכון לא הושלם. נסה שוב.");
                File.Move(updateError, Path.ChangeExtension(updateError, ".previous.log"), true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _session.Log.Write("ניקוי קבצי העדכון נכשל.", ex); }
        if (command.Contains("--smoke-test"))
        {
            await CompleteSmokeAsync();
        }
    }
    private async Task RemoveDownloadAsync(string[] command)
    {
        var at = Array.IndexOf(command, "--delete-download");
        if (at < 0 || at + 2 >= command.Length || !int.TryParse(command[at + 2], out var extractor)) return;
        try { await global::MivtzarNaki.Windows.DownloadFile.RemoveAsync(command[at + 1], _session.Environment.Root, extractor, _lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _session.Log.Write("מחיקת קובץ ההורדה נכשלה.", ex); }
    }
    private async Task CleanLeftoversAsync(bool afterUpdate)
    {
        var root = _session.Environment.Root;
        if (File.Exists(Path.Combine(root, ".updates", "update-error.log"))) return;
        try
        {
            // Right after an update the helper may still need the previous version.
            if (afterUpdate) await Task.Delay(TimeSpan.FromSeconds(15), _lifetime.Token);
            await Task.Run(() => { FolderPackage.CleanUpdates(root); global::MivtzarNaki.Windows.PortableAppUpdate.CleanHelpers(); });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _session.Log.Write("ניקוי קבצי העדכון נכשל.", ex); }
    }
    private async Task CompleteSmokeAsync()
    {
        await Task.Delay(500);
        await File.WriteAllTextAsync(Path.Combine(_session.Environment.Data, "smoke-test.txt"), $"UI loaded\nPC={ComputerVersion.Text}\nUSB={UsbVersion.Text}\nServer={ServerVersion.Text}\nRoot={_session.Environment.Root}\nElevated={DefenderSystem.IsAdministrator()}\nRTL={Root.FlowDirection}\nScale={Root.XamlRoot.RasterizationScale}\nTheme={Root.ActualTheme}\nViewportTheme={Viewport.ActualTheme}\nFixture={_fixture ?? "none"}\nComputerStatus={ComputerStatus.Text}\nUsbStatus={UsbStatus.Text}\nWindow={AppWindow.Size.Width}x{AppWindow.Size.Height}");
        if (_fixture is not null && Environment.GetCommandLineArgs().Contains("--update-shutdown-fixture")) ExitForAppUpdate();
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
        catch (Exception ex) { if (!_closed) ShowProblem("לא ניתן לקרוא את המידע. נסה לרענן."); _session.Log.Write("בדיקה נכשלה", ex); }
        finally
        {
            _checking = false;
            _offline = _session.Remote is null;
            // After a failure the wait grows: 30 seconds, 2 minutes, then 10. Success returns to 15 minutes.
            _failures = _session.Remote is null ? _failures + 1 : 0;
            if (!_closed) { _timer.Interval = TimeSpan.FromSeconds(_failures == 0 ? 900 : _failures == 1 ? 30 : _failures == 2 ? 120 : 600); Render(); }
        }
    }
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
        catch (Exception ex) { if (!_closed) ShowProblem("הפעולה נכשלה. " + FriendlyError(ex)); _session.Log.Write("הפעולה נכשלה", ex); }
        finally
        {
            _busy = _installing = false;
            _operation.Dispose(); _operation = null;
            if (!_closed) { Progress.Opacity = 0; Render(); }
        }
    }
    private static string FriendlyError(Exception ex) => ex switch
    {
        BlockedByFilterException => ex.Message,
        HttpRequestException => "אין חיבור לשרת.",
        UnauthorizedAccessException => "אין הרשאה.",
        IOException => "שגיאת קבצים. בדוק שיש מקום פנוי.",
        System.Security.Cryptography.CryptographicException => "חתימת Microsoft לא אומתה. הקובץ לא יופעל.",
        _ => ex.Message
    };
    private Progress<TransferProgress> CreateProgress() => new(p =>
    {
        if (_closed || !_busy) return;
        Progress.IsIndeterminate = p.Total is null; Progress.Value = p.Percent;
        StatusText.Text = p.Total > 0 ? $"\u2066{p.Percent:0}%\u2069 · {Size(p.Bytes)} מתוך {Size(p.Total.Value)}" : "";
    });
    private Brush Brush(StatusTone tone)
    {
        var key = _highContrast ? "HighContrast" : Root.ActualTheme == ElementTheme.Light ? "Light" : "Default";
        return (Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[key])[tone + "Brush"];
    }
    private void ApplyRows(StatusPresentation view)
    {
        ComputerStatus.Text = view.Computer.Text; ComputerDetail.Text = view.Computer.Detail;
        UsbStatus.Text = view.Usb.Text; UsbDetail.Text = view.Usb.Detail;
        var installed = _fixture is null ? _session.Computer.Updated : new DateTime(2026, 12, 6);
        var waiting = _fixture is null ? _session.Local?.Updated : new DateTime(2026, 12, 13);
        var current = installed is { } pc ? $"מעודכן ל{HebrewDate(pc)}" : "";
        var offered = waiting is { } usb ? $"זמין עדכון מ{HebrewDate(usb)}" : "יש עדכון זמין";
        ComputerCaption.Text = view.Computer.Action ? (current.Length > 0 ? $"{current}, {offered}" : offered)
            : view.Computer.Tone == StatusTone.Success ? (current.Length > 0 ? current : "המחשב מעודכן") : "";
        ComputerCaption.Visibility = ComputerCaption.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _usbCurrent = view.Usb.Tone == StatusTone.Success;
        ComputerIcon.Foreground = Brush(view.Computer.Tone);
        UsbIcon.Foreground = Brush(view.Usb.Tone);
        // A banner only for a real problem; otherwise the rows say it all.
        ComputerBar.Title = view.Computer.Text;
        ComputerBar.IsOpen = view.Computer.Tone == StatusTone.Error;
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
    }
    private void Render()
    {
        if (_closed) return;
        Viewport.RequestedTheme = Root.RequestedTheme;
        if (_fixture is not null) { RenderFixture(); return; }
        var view = StatusPresentation.Create(_session.Computer, _session.Local, _session.Remote, _session.LocalError);
        if (_localLoading) view = view with { Computer = new("קורא את מצב המחשב…", "מאמת את חבילת העדכון המקומית.", StatusTone.Action) };
        if (_checking && !_offline) view = view with { Usb = new("בודק עדכניות מול Microsoft…", "אפשר לעדכן את המחשב מחבילה מקומית תקינה.", StatusTone.Action) };
        // Not read from Microsoft yet: loading until the first check ends, then offline (retried shortly).
        var offline = _offline && _session.Remote is null;
        if (_session.Remote is null) view = view with { Usb = offline ? new("אין חיבור לשרת העדכון", "", StatusTone.Unknown) : new("בטעינה...", "", StatusTone.Action) };
        ApplyRows(view);
        // Without a package on the USB there is nothing to do or know about this computer.
        ComputerCard.Visibility = RowSeparator.Visibility = _session.Local is null ? Visibility.Collapsed : Visibility.Visible;
        ComputerVersion.Text = _session.Computer.Version is { Major: 0 } ? "אין הגדרות" : _session.Computer.Version?.ToString() ?? "בטעינה...";
        UsbVersion.Text = _session.Local?.Version.ToString() ?? (_localLoading ? "בטעינה..." : "אין עדכון");
        ServerVersion.Text = (_session.Remote ?? _session.LastRemote)?.Version?.ToString() ?? "בטעינה...";
        ShowDownloadSize(_session.Remote is null ? null : _session.DownloadSize, view.Usb.Action);
        ShowFooterVersions(offline);
        if (offline) ShowOffline();
        NetworkDetail.Text = _session.NetworkMessage + (_session.Remote is null && _session.LastCheck is { } last ? $"\nמידע מהבדיקה האחרונה בלבד: {last:g}" : "");
        DownloadButton.IsEnabled = !_busy && !_checking && !_localLoading && _session.CanDownload;
        InstallButton.IsEnabled = !_busy && !_localLoading && _session.CanInstall;
        CheckButton.IsEnabled = !_busy && !_checking;
        CancelButton.Visibility = _busy && !_installing ? Visibility.Visible : Visibility.Collapsed;
        RepairButton.Visibility = _session.Computer.Running == false && _session.Local is not null && _session.Computer.Version is not null && _session.Local.Version > _session.Computer.Version ? Visibility.Visible : Visibility.Collapsed;
        RepairButton.IsEnabled = !_busy && !_localLoading;
        AppStatus.Text = _session.AppMessage;
        AppUpdateButton.IsEnabled = !_busy && !_checking;
        ShowAppMark(_session.NewApp?.Version);
    }
    private void RenderFixture()
    {
        var usb = new Payload("fixture", new(1, 2, 3, 4), 1, "");
        var server = new RemotePayload(MicrosoftCatalog.DownloadUri, new(1, 2, 3, 5), 1, null, null, false);
        var view = StatusPresentation.Create(new(new(1, 2, 3, 3), _fixture != "notrunning", ""), _fixture == "missing" ? null : usb, _fixture == "offline" ? null : server, _fixture == "failure" ? "fixture" : null);
        if (_fixture == "success") view = StatusPresentation.Create(new(usb.Version, true, ""), usb, server with { Version = usb.Version });
        if (_fixture == "loading") view = new(new("קורא את מצב המחשב…", "מאמת את החבילה המקומית.", StatusTone.Action), new("בודק עדכניות מול Microsoft…", "עד שלושה ניסיונות קצרים.", StatusTone.Action));
        if (_fixture == "offline") view = view with { Usb = new("אין חיבור לשרת העדכון", "", StatusTone.Unknown) };
        ApplyRows(view);
        ComputerCard.Visibility = RowSeparator.Visibility = _fixture == "missing" ? Visibility.Collapsed : Visibility.Visible;
        ShowAppMark(_fixture == "appupdate" ? "9.9.9" : null);
        // Preview buttons look active; their handlers do nothing in a preview.
        CheckButton.IsEnabled = false;
        DownloadButton.IsEnabled = InstallButton.IsEnabled = AppUpdateButton.IsEnabled = true;
        RepairButton.Visibility = _fixture == "notrunning" ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = _fixture == "progress" ? Visibility.Visible : Visibility.Collapsed;
        AppStatus.Text = "עדכון מבצר נקי: בדיקת רשת מושבתת בתצוגת הבדיקה";
        StatusText.Text = _fixture == "progress" ? "\u206642%\u2069" : _fixture == "failure" ? "הפעולה לא הושלמה. החבילה הקודמת נשמרה." : "";
        StatusText.Foreground = Brush(_fixture == "failure" ? StatusTone.Error : StatusTone.Unknown);
        Progress.Opacity = _fixture is "progress" or "loading" ? 1 : 0;
        Progress.IsIndeterminate = _fixture == "loading"; Progress.Value = 42;
        ComputerVersion.Text = "1.2.3.3"; UsbVersion.Text = "1.2.3.4"; ServerVersion.Text = _fixture is "offline" or "loading" ? "בטעינה..." : "1.2.3.5";
        if (_fixture == "loading") ComputerVersion.Text = "בטעינה...";
        ShowDownloadSize(188_000_000, view.Usb.Action);
        ShowFooterVersions(_fixture == "offline");
        if (_fixture == "offline") ShowOffline();
    }
    private bool _usbCurrent;
    private static string HebrewDate(DateTime date)
    {
        var culture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.GetCultureInfo("he-IL").Clone();
        culture.DateTimeFormat.Calendar = new System.Globalization.HebrewCalendar();
        return date.ToString("d בMMMM yyyy", culture);
    }
    private static string Size(long bytes) => $"\u2066{(Math.Floor(bytes / 1048576d * 100) / 100).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} MB\u2069"; // Two digits, cut and never rounded up.
    // Users pay for data: say how much before they press.
    private void ShowDownloadSize(long? bytes, bool offered) =>
        UsbCaption.Text = bytes > 0 && (offered || _usbCurrent) ? $"{(offered ? "גודל ההורדה" : "גודל הקובץ")}: {Size(bytes.Value)}" : "";
    private async Task ShowAppSizeAsync(AppRelease release, string message)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            using var request = new HttpRequestMessage(HttpMethod.Head, release.DownloadUrl);
            using var response = await http.SendAsync(request, _lifetime.Token);
            if (response.IsSuccessStatusCode && response.Content.Headers.ContentLength is > 0 and var length && AppCard.Message == message)
                AppCard.Message = $"{message} · {Size(length)}";
        }
        catch (Exception ex) { _session.Log.Write("גודל עדכון מבצר נקי לא ידוע.", ex); }
    }
    // Without internet the cloud version means nothing, so it is not shown.
    private void ShowFooterVersions(bool offline)
    {
        FooterComputer.Text = $"מחשב \u2066{ComputerVersion.Text}\u2069";
        FooterUsb.Text = _session.Local is null && _fixture is null && !_localLoading ? "אין עדכון שמור" : $"שמור \u2066{UsbVersion.Text}\u2069";
        FooterCloud.Text = $"גרסת Microsoft עדכנית \u2066{ServerVersion.Text}\u2069";
        FooterCloud.Visibility = FooterCloudDot.Visibility = offline ? Visibility.Collapsed : Visibility.Visible;
    }
    private void ShowOffline()
    {
        UsbIcon.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Visible;
        UsbCaption.Text = "אין חיבור לשרת העדכון";
    }
    private void ShowAppMark(string? release)
    {
        // Open once per release, so closing the banner is respected.
        if (release == _announcedApp) return;
        _announcedApp = release;
        var feed = _fixture == "appupdate"
            ? new AppRelease("9.9.9", "", "", "", WhatsNew: "תיקון בבדיקת החיבור.", ButtonText: "הסבר מלא", ButtonUrl: "https://github.com/talmidhon/MivtzarNaki",
                History: [new("9.9.9", "תיקון בבדיקת החיבור.\nתאריכים עבריים."), new("9.8.0", "עדכון חלקי: יורדים רק כמה MB."), new("9.7.1", "מצב Defender מתרענן בחזרה לחלון.")]).For(new Version(9, 7, 0))
            : _session.NewApp;
        static bool Has(string? text) => !string.IsNullOrWhiteSpace(text);
        AppCard.Severity = feed?.Critical == true ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
        AppCard.Title = Has(feed?.Title) ? feed!.Title : "יש גרסה חדשה";
        if (release is not null) AppCard.Message = Has(feed?.Message) ? feed!.Message : $"גרסה {release.TrimStart('v')}";
        _whatsNew = feed?.WhatsNew;
        WhatsNewButton.Visibility = Has(_whatsNew) ? Visibility.Visible : Visibility.Collapsed;
        AppLinkButton.Visibility = feed?.Link is null ? Visibility.Collapsed : Visibility.Visible;
        AppLinkButton.Content = feed?.ButtonText; AppLinkButton.NavigateUri = feed?.Link;
        AppExtras.Visibility = Has(_whatsNew) || feed?.Link is not null ? Visibility.Visible : Visibility.Collapsed;
        if (release is not null && _session.NewApp is { } offered) _ = ShowAppSizeAsync(offered, AppCard.Message);
        AppCard.IsOpen = release is not null;
    }
    private string? _whatsNew;
    private async void WhatsNew_Click(object sender, RoutedEventArgs args)
    {
        var text = new TextBlock { Text = _whatsNew, TextWrapping = TextWrapping.Wrap };
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, FlowDirection = FlowDirection.RightToLeft, Title = "מה חדש", Content = new ScrollViewer { Content = text }, CloseButtonText = "סגור", RequestedTheme = Root.ActualTheme };
        await dialog.ShowAsync();
    }
    private void ShowProblem(string message) { StatusText.Text = message; StatusText.Foreground = Brush(StatusTone.Error); }
    private async Task<bool> Confirm(string title, string content, string action)
    {
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, FlowDirection = FlowDirection.RightToLeft, Title = title, Content = content, PrimaryButtonText = action, CloseButtonText = "ביטול", DefaultButton = ContentDialogButton.Close, RequestedTheme = Root.ActualTheme };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    private async void Check_Click(object sender, RoutedEventArgs args)
    {
        _offline = false; // Show loading again while checking.
        await RefreshAsync(true);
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
            if (!await Confirm("נדרשת הרשאת מנהל", "Windows יבקש אישור להתקנה.", "המשך")) return;
            await _session.InstallAsync(true, token);
        }
    }, installing: true);
    private async void Repair_Click(object sender, RoutedEventArgs args)
    {
        if (_busy || _fixture is not null) return;
        await RunAsync(async _ =>
        {
            if (!await Confirm("להפעיל את Defender?", "השירות כבוי. ההפעלה דורשת הרשאת מנהל, ולא משנה מדיניות או אנטיוירוס אחר.", "הפעל")) return;
            await _session.StartDefenderAsync();
        }, installing: true);
    }
    private async void AppUpdate_Click(object sender, RoutedEventArgs args) => await RunAsync(async token =>
    {
        AppCard.Severity = InfoBarSeverity.Informational;
        AppUpdateButton.Content = "מוריד…";
        try { await _session.UpdateAppAsync(CreateProgress(), token); }
        catch (OperationCanceledException) { AppUpdateButton.Content = "עדכן"; throw; }
        catch (Exception ex)
        {
            _session.Log.Write("עדכון מבצר נקי נכשל", ex);
            AppCard.Severity = InfoBarSeverity.Error;
            AppCard.Message = "ההורדה נכשלה. נסה שוב.";
            AppUpdateButton.Content = "עדכן";
            return;
        }
        AppCard.Severity = InfoBarSeverity.Success;
        AppCard.Message = "מתקין. התוכנה תיפתח מחדש.";
        AppUpdateButton.Visibility = Visibility.Collapsed;
        ExitForAppUpdate();
    });
    private void ExitForAppUpdate()
    {
        // Closing the window alone is not the update handoff. End the WinUI
        // application so the helper can observe process exit and release App files.
        _installing = false;
        _timer.Stop(); _contrastTimer.Stop(); _lifetime.Cancel();
        Close();
        Application.Current.Exit();
    }
    private async void Github_Click(object sender, RoutedEventArgs args) =>
        await global::Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/talmidhon"));
    private async void Mitmachim_Click(object sender, RoutedEventArgs args) =>
        await global::Windows.System.Launcher.LaunchUriAsync(new Uri("https://mitmachim.top/user/%D7%AA%D7%9C%D7%9E%D7%99%D7%93%D7%94%D7%95%D7%9F"));
    private void Cancel_Click(object sender, RoutedEventArgs args) => _operation?.Cancel();
}
