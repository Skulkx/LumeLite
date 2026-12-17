using System;
using System.Windows;

namespace LumeLite.WPF.Services;

public static class ThemeService
{
    public static void Apply(bool isLight)
    {
        var dicts = Application.Current.Resources.MergedDictionaries;
        dicts.Clear();
        var src = isLight ? "Themes/LightTheme.xaml" : "Themes/DarkTheme.xaml";
        dicts.Add(new ResourceDictionary { Source = new Uri(src, UriKind.Relative) });
    }
}
