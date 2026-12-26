using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace StudioMute;

sealed partial class SettingsWindow
{
    // Stay underneath the opaque swap chain for its whole lifetime. A missed
    // present, resize or detached panel must never reveal an unfiltered desktop.
    readonly Border frostCover = new() { IsHitTestVisible = false };
    readonly SolidColorBrush coverBrush = new();

    partial void InitializeFrostCover(Grid root)
    {
        bool dark = personal.theme switch
        {
            "dark" or "oled" => true,
            "light" => false,
            _ => windowsUi.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background).R < 128
        };
        var paper = Ink(personal.theme == "oled" ? 0u : dark ? 0x101621u : 0xF5F8FFu);
        frostCover.Background = coverBrush;
        UpdateFrostCover(personal.blur > 0 && personal.opacity < 100, paper);
        root.Children.Add(frostCover);
    }

    partial void UpdateFrostCover(bool required, Color paper)
    {
        if (coverBrush.Color != paper) coverBrush.Color = paper;
        frostCover.Opacity = required ? 1 : 0;
    }
}
