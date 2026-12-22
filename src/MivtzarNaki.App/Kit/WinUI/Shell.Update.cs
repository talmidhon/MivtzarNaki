#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Talmidhon.Kit.Texts;

namespace Talmidhon.Kit;

// הודעת העדכון, ההתקנה בלחיצה וההתקנה לבד.
public sealed partial class Shell
{
    private AppRelease? _offer;
    private string? _announced;
    private bool _checking, _checkAgain, _updating, _downloadFailed;
    private CancellationTokenSource? _download;

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>בודק ברקע. בכישלון או בלי חיבור לא מוצג כלום.</summary>
    public async Task CheckUpdateAsync()
    {
        if (_checking || _updating) { _checkAgain = _checking; return; }
        _checking = true;
        AppRelease? found;
        try
        {
            do { _checkAgain = false; found = await _host.FindUpdateAsync(_lifetime.Token); } while (_checkAgain);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
        catch (Exception ex) { _host.Log.Write("בדיקת העדכון נכשלה", ex); return; }
        finally { _checking = false; }
        await OfferAsync(found);
    }

    /// <summary>מציג גרסה שנמצאה, או מסיר את ההודעה. אם מתאים, גם מתקין לבד.</summary>
    public async Task OfferAsync(AppRelease? release)
    {
        if (_updating || _lifetime.IsCancellationRequested) return;
        _offer = release;
        // נפתחת פעם אחת לכל גרסה, כדי שמי שסגר אותה לא יראה אותה שוב בכל בדיקה
        if (release?.Version != _announced)
        {
            _announced = release?.Version;
            if (release is null) UpdateBar.IsOpen = false; else ShowOffer(release);
        }
        await UpdateByItselfAsync();
    }

    private void ShowOffer(AppRelease release)
    {
        static bool Has(string? text) => !string.IsNullOrWhiteSpace(text);
        UpdateBar.Severity = release.Critical ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
        UpdateBar.IsClosable = !release.Critical;
        UpdateBar.Title = Has(release.Title) ? release.Title : Say("kit.update.title");
        UpdateBar.Message = Has(release.Message) ? release.Message : Say("kit.version", ("version", $"\u2066{release.Version?.TrimStart('v')}\u2069"));
        WhatsNewButton.Visibility = Show(Has(release.WhatsNew));
        UpdateLink.Content = release.ButtonText;
        UpdateLink.NavigateUri = release.Link;
        UpdateLink.Visibility = Show(release.Link is not null);
        UpdateLinks.Visibility = Show(Has(release.WhatsNew) || release.Link is not null);
        UpdateBar.IsOpen = true;
        _ = DescribeAsync(release, UpdateBar.Message ?? "");
    }

    private async Task DescribeAsync(AppRelease release, string message)
    {
        try
        {
            if (await _host.DescribeUpdateAsync(release, _lifetime.Token) is { Length: > 0 } more && UpdateBar.Message == message) UpdateBar.Message = $"{message} · {more}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _host.Log.Write("פרטי העדכון לא ידועים", ex); }
    }

    private async void WhatsNew_Click(object sender, RoutedEventArgs args) =>
        await AskAsync(NewDialog(Say("kit.update.whatsNew"), _offer?.WhatsNew ?? "", Say("kit.close")));

    private async void Update_Click(object sender, RoutedEventArgs args) => await InstallAsync();

    private async Task UpdateByItselfAsync()
    {
        var version = _offer?.Version;
        if (_downloadFailed || !_host.CanInstall || _lifetime.IsCancellationRequested ||
            !AutoUpdate.ShouldInstall(_host.Choices.AutoUpdate, version, _host.Choices.AutoTried, _host.Busy || _updating || _checking || Asking, !_away)) return;
        _host.Log.Write($"עדכון אוטומטי ל-{version}");
        // נשמר לפני הניסיון: גרסה שלא עולה ומשוחזרת לא מותקנת לבד שוב ושוב
        if (!Save(_host.Choices with { AutoTried = version }) || await InstallAsync()) return;
        // ההורדה נכשלה וכלום לא הוחלף, ולכן בהפעלה הבאה מותר לנסות שוב
        _downloadFailed = true;
        Save(_host.Choices with { AutoTried = null });
    }

    /// <summary>true כשהגרסה החדשה בדרך והתוכנה נסגרת.</summary>
    private async Task<bool> InstallAsync()
    {
        if (_updating || _host.Busy || !_host.CanInstall || _offer is not { } release) return false;
        _updating = true;
        _host.OnUpdating(true);
        UpdateButton.IsEnabled = UpdateBar.IsClosable = false;
        UpdateProgress.IsIndeterminate = true;
        UpdateProgress.Visibility = Visibility.Visible;
        using var download = _download = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            var progress = new Progress<double>(done => { UpdateProgress.IsIndeterminate = false; UpdateProgress.Value = done; });
            await Task.Run(() => _host.InstallUpdateAsync(progress, download.Token));
        }
        catch (Exception ex)
        {
            _updating = false;
            _download = null;
            if (_lifetime.IsCancellationRequested) return false;
            _host.OnUpdating(false);
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateButton.IsEnabled = true;
            if (ex is OperationCanceledException && download.IsCancellationRequested) { ShowOffer(release); return false; }
            _host.Log.Write("העדכון נכשל", ex);
            UpdateBar.IsClosable = !release.Critical;
            UpdateBar.Severity = InfoBarSeverity.Error;
            UpdateBar.Message = ex is KitException ? ex.Message : Say("kit.update.failed");
            UpdateBar.IsOpen = true;
            return false;
        }
        _download = null;
        ExitForUpdate();
        return true;
    }

    /// <summary>עוצר הורדה של עדכון, וההצעה חוזרת.</summary>
    public void CancelUpdate() => _download?.Cancel();

    /// <summary>סגירת החלון לבדה לא מספיקה: ההחלפה מחכה שהתהליך ייגמר וישחרר את הקבצים.</summary>
    public void ExitForUpdate()
    {
        _lifetime.Cancel();
        _window.Close();
        Application.Current.Exit();
    }
}
