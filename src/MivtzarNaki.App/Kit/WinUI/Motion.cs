#nullable enable
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Talmidhon.Kit;

/// <summary>תנועה שאומרת משהו. כשהאנימציות כבויות ב-Windows אין תנועה.</summary>
public static class Motion
{
    /// <summary>האייקון מסתובב בזמן הפעולה. מה שמוחזר עוצר אותו.</summary>
    public static Action Spin(FrameworkElement icon)
    {
        if (!new UISettings().AnimationsEnabled) return () => { };
        var turn = new RotateTransform();
        (icon.RenderTransformOrigin, icon.RenderTransform) = (new(.5, .5), turn);
        var story = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        // בעברית הצירים הפוכים, ולכן זווית חיובית נראית נגד כיוון השעון
        var turnTo = icon.FlowDirection == FlowDirection.RightToLeft ? -360 : 360;
        var full = new DoubleAnimation { From = 0, To = turnTo, Duration = TimeSpan.FromMilliseconds(900) };
        Storyboard.SetTarget(full, turn);
        Storyboard.SetTargetProperty(full, "Angle");
        story.Children.Add(full);
        story.Begin();
        return () => { story.Stop(); icon.RenderTransform = null; };
    }

    /// <summary>חץ חזרה: האייקון זז מעט לכיוון שלו כשלוחצים, וחוזר כשעוזבים. נקרא פעם אחת לכל כפתור.</summary>
    public static void Nudge(Button button)
    {
        if (button.Content is not UIElement icon) return;
        // עטיפה, כי WinUI הופך את החץ בעברית דרך אותה תכונה של האייקון עצמו
        var place = new TranslateTransform();
        button.Content = null;
        button.Content = new Grid { RenderTransform = place, Children = { icon } };

        void Move(double x)
        {
            if (!new UISettings().AnimationsEnabled) return;
            var move = new DoubleAnimation { To = x, Duration = TimeSpan.FromMilliseconds(110), EasingFunction = new QuadraticEase() };
            Storyboard.SetTarget(move, place);
            Storyboard.SetTargetProperty(move, "X");
            var story = new Storyboard();
            story.Children.Add(move);
            story.Begin();
        }
        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Move(-3)), true);
        PointerEventHandler back = (_, _) => Move(0);
        button.AddHandler(UIElement.PointerReleasedEvent, back, true);
        button.AddHandler(UIElement.PointerCaptureLostEvent, back, true);
    }
}
