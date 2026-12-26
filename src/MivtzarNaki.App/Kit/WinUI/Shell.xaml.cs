#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using static Talmidhon.Kit.Texts;

namespace Talmidhon.Kit;

/// <summary>המסך המשותף לתוכנות הקטנות. התוכן של התוכנה נכתב בתוכו, והפעולות שלה מגיעות דרך IShellHost.</summary>
[ContentProperty(Name = nameof(Body))]
public sealed partial class Shell : UserControl
{
    private readonly CancellationTokenSource _lifetime = new();
    // עדכון אוטומטי מחכה שהחלון לא יהיה בשימוש דקה
    private readonly DispatcherTimer _awayTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private Window _window = null!;
    private IShellHost _host = null!;
    private bool _away;

    public Shell() => InitializeComponent();

    /// <summary>תוכן התוכנה.</summary>
    public UIElement? Body { get => BodyHost.Content as UIElement; set => BodyHost.Content = value; }

    /// <summary>לפני הכותרת, למשל כפתור חזרה.</summary>
    public UIElement? HeaderStart { get => HeaderStartHost.Content as UIElement; set => HeaderStartHost.Content = value; }

    /// <summary>שורה נוספת מעל שורת הגרסה.</summary>
    public UIElement? FooterTop
    {
        get => FooterTopHost.Content as UIElement;
        set { FooterTopHost.Content = value; FooterTopHost.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible; }
    }

    public string Title { get => TitleText.Text; set => TitleText.Text = value; }

    public string Subtitle
    {
        get => SubtitleText.Text;
        set { SubtitleText.Text = value; SubtitleText.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible; }
    }

    /// <summary>הצורה הרחבה: המסך יושב בתוך תפריט צד, ומה שבשלוש הנקודות עובר למסך ההגדרות. נקבע פעם אחת, לפני Attach.</summary>
    public bool Wide { get; set; }

    public string Version { get => VersionText.Text; set => VersionText.Text = value; }
    public bool CanRefresh { get => RefreshItem.IsEnabled; set => RefreshItem.IsEnabled = value; }

    /// <summary>הודעת התקלה שמעל התוכן.</summary>
    public InfoBar Problem => ProblemBar;

    /// <summary>לבדיקות: הערכים שהוחלו בפועל על המסך.</summary>
    public FlowDirection ContentDirection => Root.FlowDirection;
    public ElementTheme BackgroundTheme => Viewport.ActualTheme;

    /// <summary>חלונית פתוחה. חלונית שהתוכנה פותחת בעצמה מסמנת את זה כאן.</summary>
    public bool Asking { get; set; }

    /// <summary>נקרא פעם אחת, אחרי InitializeComponent. הגדלים לפני ההגדלה של Windows.</summary>
    public void Attach(Window window, IShellHost host, string version, int width = 0, int height = 0, int minWidth = 0, int minHeight = 0)
    {
        static int Or(int asked, int design) => asked > 0 ? asked : design;
        (width, height) = (Or(width, Wide ? Design.WideWidth : Design.Width), Or(height, Wide ? Design.WideHeight : Design.Height));
        (minWidth, minHeight) = (Or(minWidth, Wide ? Design.WideMinWidth : Design.MinWidth), Or(minHeight, Wide ? Design.WideMinHeight : Design.MinHeight));
        (_window, _host) = (window, host);
        (Title, Subtitle, Version, window.Title) = (Say("app.name"), Say("app.about"), version, Say("app.name"));
        var icon = Path.Combine(AppContext.BaseDirectory, "app.ico");
        if (File.Exists(icon)) window.AppWindow.SetIcon(icon);
        RTLHelper.Apply(window, Wide ? (FrameworkElement)window.Content : Root);
        if (Wide) UseWide();
        if (Wide) OpenWide(width, height);
        else window.AppWindow.Resize(new(width, height));
        var command = Environment.GetCommandLineArgs();
        if (command.Contains("--theme=dark")) ((FrameworkElement)(Wide ? window.Content : this)).RequestedTheme = ElementTheme.Dark;
        if (command.Contains("--theme=light")) ((FrameworkElement)(Wide ? window.Content : this)).RequestedTheme = ElementTheme.Light;
        // השורה התחתונה נשארת בתחתית החלון
        Viewport.SizeChanged += (_, args) => Root.MinHeight = args.NewSize.Height;
        host.Log.Detailed = DebugMode.IsOn(host.Choices.DebugUntil, DateTimeOffset.Now);

        void Fit(object sender, RoutedEventArgs args)
        {
            Loaded -= Fit;
            var scale = XamlRoot.RasterizationScale;
            var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int Wide(int size) => Math.Min((int)(size * scale), area.Width - 24);
            int High(int size) => Math.Min((int)(size * scale), area.Height - 24);
            if (!this.Wide) window.AppWindow.Resize(new(Wide(width), High(height)));
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
                (presenter.PreferredMinimumWidth, presenter.PreferredMinimumHeight) = (Wide(minWidth), High(minHeight));
            FocusView();
            Viewport.ChangeView(null, 0, null, true);
        }
        Loaded += Fit;

        // חלון שנפתח ברקע לא מקבל Activated, ולכן הספירה מתחילה מיד
        _awayTimer.Tick += async (_, _) => { _awayTimer.Stop(); _away = true; await UpdateByItselfAsync(); };
        _awayTimer.Start();
        window.Activated += (_, args) =>
        {
            _away = false; _awayTimer.Stop();
            if (args.WindowActivationState == WindowActivationState.Deactivated) _awayTimer.Start();
        };
        window.Closed += (_, _) => { _awayTimer.Stop(); _lifetime.Cancel(); };
    }

    /// <summary>בלי מסגרת מיקוד על כפתור לפני שהמשתמש פעל.</summary>
    public void FocusView() => Viewport.Focus(FocusState.Programmatic);

    public void ShowProblem(string title, string message = "")
    {
        (ProblemBar.Title, ProblemBar.Message, ProblemBar.IsOpen) = (title, message, true);
    }

    // ---- חלוניות

    public ContentDialog NewDialog(string title, string text, string close) => new()
    {
        XamlRoot = XamlRoot, FlowDirection = FlowDirection.RightToLeft, RequestedTheme = ActualTheme,
        Title = title, CloseButtonText = close, DefaultButton = ContentDialogButton.Close,
        Content = new ScrollViewer { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } }
    };

    public async Task<ContentDialogResult> AskAsync(ContentDialog dialog)
    {
        Asking = true;
        try { return await dialog.ShowAsync(); }
        finally { Asking = false; }
    }

    /// <summary>ברירת המחדל היא ביטול.</summary>
    public async Task<bool> ConfirmAsync(string title, string text, string action)
    {
        var dialog = NewDialog(title, text, Say("kit.cancel"));
        dialog.PrimaryButtonText = action;
        return await AskAsync(dialog) == ContentDialogResult.Primary;
    }

    // ---- תפריט

    private void Menu_Click(object sender, RoutedEventArgs args) =>
        SideMenu.ShowAt(MenuButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });

    private void SideMenu_Opening(object? sender, object args)
    {
        var choices = _host.Choices;
        AutoToggle.IsChecked = choices.AutoUpdate;
        BetaToggle.IsChecked = choices.Beta;
        DebugToggle.IsChecked = DebugMode.IsOn(choices.DebugUntil, DateTimeOffset.Now);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs args) => await _host.RefreshAsync();

    private void Auto_Click(object sender, RoutedEventArgs args) => Save(_host.Choices with { AutoUpdate = AutoToggle.IsChecked });

    private void Debug_Click(object sender, RoutedEventArgs args) =>
        Save(_host.Choices with { DebugUntil = DebugToggle.IsChecked ? DebugMode.Until(DateTimeOffset.Now) : null });

    private async void Beta_Click(object sender, RoutedEventArgs args) => await ChooseBetaAsync(BetaToggle.IsChecked);

    private async Task ChooseBetaAsync(bool join)
    {
        if (join && !await ConfirmAsync(Say("kit.beta"), Say("kit.beta.text"), Say("kit.beta.join"))) return;
        if (Save(_host.Choices with { Beta = join })) await CheckUpdateAsync();
    }

    private bool Save(MenuChoices choices)
    {
        if (!_host.Save(choices)) return false;
        _host.Log.Detailed = DebugMode.IsOn(choices.DebugUntil, DateTimeOffset.Now);
        return true;
    }

    private async void Report_Click(object sender, RoutedEventArgs args)
    {
        string? path = null;
        string text;
        try
        {
            path = await Task.Run(_host.CreateReport);
            text = Say("kit.report.text", ("file", $"\u2066{Path.GetFileName(path)}\u2069"), ("email", $"\u2066{FaultReport.Email}\u2069"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _host.Log.Write("הכנת הדיווח נכשלה", ex);
            text = Say("kit.report.failed");
        }
        var dialog = NewDialog(Say("kit.report"), text, Say("kit.close"));
        if (path is not null) { dialog.PrimaryButtonText = Say("kit.report.show"); dialog.DefaultButton = ContentDialogButton.Primary; }
        if (await AskAsync(dialog) == ContentDialogResult.Primary)
            System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"")?.Dispose();
    }

    // ---- שורה תחתונה

    private async void Github_Click(object sender, RoutedEventArgs args) =>
        await global::Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/talmidhon"));

    private async void Forum_Click(object sender, RoutedEventArgs args) =>
        await global::Windows.System.Launcher.LaunchUriAsync(new Uri("https://mitmachim.top/user/%D7%AA%D7%9C%D7%9E%D7%99%D7%93%D7%94%D7%95%D7%9F"));
}
