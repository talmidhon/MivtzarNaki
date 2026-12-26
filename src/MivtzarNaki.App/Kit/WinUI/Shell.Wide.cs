#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using static Talmidhon.Kit.Texts;

namespace Talmidhon.Kit;

// הצורה הרחבה: דפים, ומסך הגדרות במקום שלוש הנקודות.
public sealed partial class Shell
{
    private bool _showing;

    /// <summary>
    /// מחליף דף. action: הפעולה הראשית של הדף, ליד הכותרת.
    /// דף רגיל ממלא את החלון וגולל בעצמו. דף ההגדרות גולל כולו, ומתחתיו מופיעות ההגדרות המשותפות ושורת הגרסה.
    /// </summary>
    public void ShowPage(string title, UIElement body, UIElement? action = null, bool settings = false)
    {
        (Title, HeaderEndHost.Content) = (title, action);
        EndPart.Visibility = SoftwarePart.Visibility = Show(settings);
        BodyRow.Height = settings ? GridLength.Auto : new(1, GridUnitType.Star);
        EndRow.Height = settings ? new(1, GridUnitType.Star) : GridLength.Auto;
        Viewport.VerticalScrollMode = settings ? ScrollMode.Auto : ScrollMode.Disabled;
        Viewport.VerticalScrollBarVisibility = settings ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        if (settings) ShowChoices();
        Body = body;
        Viewport.ChangeView(null, 0, null, true);
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);

    /// <summary>נפתח מוגדל, או כמו שהמשתמש השאיר. הגודל הרגיל נקבע קודם, במרכז, בשביל מי שמקטין.</summary>
    private void OpenWide(int width, int height)
    {
        var window = _window.AppWindow;
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(_window)) / 96d;
        var area = DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Primary).WorkArea;
        var (w, h) = (Math.Min((int)(width * scale), area.Width - 24), Math.Min((int)(height * scale), area.Height - 24));
        window.MoveAndResize(new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        // לצילום התוכנה: תמיד באותו גודל, בלי לשנות את הבחירה השמורה
        if (window.Presenter is not OverlappedPresenter presenter || Array.IndexOf(Environment.GetCommandLineArgs(), "--windowed") >= 0) return;
        if (!_host.Windowed) presenter.Maximize();
        window.Changed += (_, args) =>
        {
            if (!args.DidSizeChange || presenter.State == OverlappedPresenterState.Minimized) return;
            var windowed = presenter.State == OverlappedPresenterState.Restored;
            if (_host.Windowed != windowed) _host.Windowed = windowed;
        };
    }

    private void UseWide()
    {
        Subtitle = "";
        MenuButton.Visibility = Visibility.Collapsed;
        Viewport.ContextFlyout = null;
        Viewport.Background = null;
        BodyHost.ContentTransitions = [new EntranceThemeTransition { FromHorizontalOffset = 0, FromVerticalOffset = 12 }];

        // בצורה הצרה F5 שייך לתפריט
        var refresh = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.F5 };
        refresh.Invoked += async (_, args) => { args.Handled = true; await _host.RefreshAsync(); };
        Root.KeyboardAccelerators.Add(refresh);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        AutoSwitch.Toggled += (_, _) => Choose(_host.Choices with { AutoUpdate = AutoSwitch.IsOn });
        DebugSwitch.Toggled += (_, _) => Choose(_host.Choices with { DebugUntil = DebugSwitch.IsOn ? DebugMode.Until(DateTimeOffset.Now) : null });
        BetaSwitch.Toggled += async (_, _) => { if (!_showing) { await ChooseBetaAsync(BetaSwitch.IsOn); ShowChoices(); } };
        ReportButton.Click += Report_Click;
    }

    private void Choose(MenuChoices choices)
    {
        if (_showing) return;
        Save(choices);
        ShowChoices();
    }

    /// <summary>המתגים מראים את מה שנשמר, גם כשהשמירה נכשלה או שהמשתמש ביטל.</summary>
    private void ShowChoices()
    {
        var choices = _host.Choices;
        _showing = true;
        AutoSwitch.IsOn = choices.AutoUpdate;
        BetaSwitch.IsOn = choices.Beta;
        DebugSwitch.IsOn = DebugMode.IsOn(choices.DebugUntil, DateTimeOffset.Now);
        _showing = false;
    }
}
