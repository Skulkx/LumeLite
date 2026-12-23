using System;
using System.Windows;

namespace LumeLite.WPF.Services;

public static class ThemeService
{
    private static bool? _appliedIsLight;

    /// <summary>
    /// Applies the theme once. Re-applying the theme that is already loaded is a no-op:
    /// removing and re-adding the dictionary would force every DynamicResource in the window
    /// to resolve again - a noticeable stall when called during startup restore.
    /// </summary>
    public static void Apply(bool isLight)
    {
        if (_appliedIsLight == isLight) return;

        var app = Application.Current;
        if (app is null) return;

        var dicts = app.Resources.MergedDictionaries;
        dicts.Clear();
        var src = isLight ? "Themes/LightTheme.xaml" : "Themes/DarkTheme.xaml";
        dicts.Add(new ResourceDictionary { Source = new Uri(src, UriKind.Relative) });
        _appliedIsLight = isLight;
    }
}
