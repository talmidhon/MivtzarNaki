#nullable enable
using Microsoft.UI.Xaml.Markup;

namespace Talmidhon.Kit;

/// <summary>טקסט מקובץ השפה בתוך XAML: Text="{kit:Word Key=app.name}".</summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class Word : MarkupExtension
{
    public string Key { get; set; } = "";
    protected override object ProvideValue() => Texts.Say(Key);
}
