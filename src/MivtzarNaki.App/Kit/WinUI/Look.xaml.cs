#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Talmidhon.Kit;

public sealed partial class Look : ResourceDictionary
{
    private static Look? _current;

    public Look()
    {
        InitializeComponent();
        _current = this;
    }

    /// <summary>צבע מצב לקוד: Success, Action, Attention, Error, Unknown. ב-XAML משתמשים ב-ThemeResource, שמתחלף לבד.</summary>
    public static Brush StateBrush(string state, ElementTheme theme, bool highContrast) =>
        (Brush)((ResourceDictionary)_current!.ThemeDictionaries[highContrast ? "HighContrast" : theme == ElementTheme.Light ? "Light" : "Default"])[state + "Brush"];
}
