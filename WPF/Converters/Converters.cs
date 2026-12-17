using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using LumeLite.Core.Models;
using LumeLite.WPF.ViewModels;

namespace LumeLite.WPF.Converters;

// ─── 1. HexToSolidBrushConverter ────────────────────────────────────────────
[ValueConversion(typeof(string), typeof(SolidColorBrush))]
public class HexToSolidBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string hex || string.IsNullOrWhiteSpace(hex))
            return Brushes.Transparent;

        try
        {
            var color = (Color)ColorConverter.ConvertFromString(hex)!;
            return new SolidColorBrush(color);
        }
        catch
        {
            return Brushes.Transparent;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

// ─── 2. HexToSourceRowBrushConverter ────────────────────────────────────────
[ValueConversion(typeof(string), typeof(SolidColorBrush))]
public class HexToSourceRowBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string hex || string.IsNullOrWhiteSpace(hex))
            return Brushes.Transparent;

        try
        {
            var color = (Color)ColorConverter.ConvertFromString(hex)!;
            return new SolidColorBrush(Color.FromArgb(18, color.R, color.G, color.B));
        }
        catch
        {
            return Brushes.Transparent;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

// ─── Shared helper ───────────────────────────────────────────────────────────
file static class ThemeRes
{
    internal static SolidColorBrush Brush(string key, Color fallback)
        => Application.Current?.Resources[key] as SolidColorBrush
           ?? new SolidColorBrush(fallback);
}

// ─── 3. LogLevelToColorConverter ─────────────────────────────────────────────
[ValueConversion(typeof(LogLevel), typeof(SolidColorBrush))]
public class LogLevelToColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is LogLevel level ? LevelToBrush(level) : Brushes.Transparent;
    }

    internal static SolidColorBrush LevelToBrush(LogLevel level) => level switch
    {
        LogLevel.Critical => ThemeRes.Brush("ErrorRedBrush",      Color.FromRgb(0xFF, 0x52, 0x52)),
        LogLevel.Error    => ThemeRes.Brush("ErrorRedBrush",      Color.FromRgb(0xEF, 0x53, 0x50)),
        LogLevel.Warning  => ThemeRes.Brush("WarningYellowBrush", Color.FromRgb(0xFF, 0xC1, 0x07)),
        LogLevel.Info     => ThemeRes.Brush("AccentBlueBrush",    Color.FromRgb(0x64, 0xB5, 0xF6)),
        LogLevel.Debug    => ThemeRes.Brush("SuccessGreenBrush",  Color.FromRgb(0x9C, 0xCC, 0x65)),
        LogLevel.Trace    => ThemeRes.Brush("TextMutedBrush",     Color.FromRgb(0x96, 0x96, 0x96)),
        _                 => ThemeRes.Brush("TextMutedBrush",     Color.FromRgb(0xC8, 0xC8, 0xC8)),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

// ─── 4. LogLevelToBadgeColorConverter ────────────────────────────────────────
[ValueConversion(typeof(LogLevel), typeof(SolidColorBrush))]
public class LogLevelToBadgeColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not LogLevel level)
            return Brushes.Transparent;

        return level switch
        {
            LogLevel.Critical => AlphaFrom("ErrorRedBrush",      Color.FromRgb(0xFF, 0x52, 0x52), 60),
            LogLevel.Error    => AlphaFrom("ErrorRedBrush",      Color.FromRgb(0xEF, 0x53, 0x50), 40),
            LogLevel.Warning  => AlphaFrom("WarningYellowBrush", Color.FromRgb(0xFF, 0xC1, 0x07), 40),
            LogLevel.Info     => AlphaFrom("AccentBlueBrush",    Color.FromRgb(0x64, 0xB5, 0xF6), 20),
            LogLevel.Debug    => AlphaFrom("SuccessGreenBrush",  Color.FromRgb(0x9C, 0xCC, 0x65), 20),
            _                 => Brushes.Transparent,
        };
    }

    private static SolidColorBrush AlphaFrom(string key, Color fallback, byte alpha)
    {
        var brush = ThemeRes.Brush(key, fallback);
        var c = brush.Color;
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

// ─── 5. BoolToVisibilityConverter ────────────────────────────────────────────
[ValueConversion(typeof(bool), typeof(Visibility))]
public class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool visible = value is Visibility v && v == Visibility.Visible;
        return Invert ? !visible : visible;
    }
}

// ─── 6. NullToVisibilityConverter ────────────────────────────────────────────
[ValueConversion(typeof(object), typeof(Visibility))]
public class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

// ─── 7. IntToVisibilityConverter ─────────────────────────────────────────────
[ValueConversion(typeof(int), typeof(Visibility))]
public class IntToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is int i && i > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

// ─── 8. AnalysisSeverityToColorConverter ─────────────────────────────────────
[ValueConversion(typeof(LogLevel), typeof(SolidColorBrush))]
public class AnalysisSeverityToColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is LogLevel level ? LevelToBrush(level) : Brushes.Transparent;
    }

    private static SolidColorBrush LevelToBrush(LogLevel level) => level switch
    {
        LogLevel.Critical or LogLevel.Error => ThemeRes.Brush("ErrorRedBrush",      Color.FromRgb(0xEF, 0x53, 0x50)),
        LogLevel.Warning                    => ThemeRes.Brush("WarningYellowBrush", Color.FromRgb(0xFF, 0xC1, 0x07)),
        _                                   => ThemeRes.Brush("AccentBlueBrush",    Color.FromRgb(0x64, 0xB5, 0xF6)),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

// ─── 9. RatioToWidthConverter (IMultiValueConverter) ─────────────────────────
public class RatioToWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2)
            return 2.0;

        double ratio    = values[0] is double d0 ? d0 : 0.0;
        double maxWidth = values[1] is double d1 ? d1 : 0.0;

        return Math.Max(2.0, ratio * Math.Max(maxWidth, 1.0));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => Array.Empty<object>();
}

// ─── 10. RatioToPercentConverter ─────────────────────────────────────────────
[ValueConversion(typeof(double), typeof(string))]
public class RatioToPercentConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is double d)
            return $"{d * 100.0:F1} %";
        return "—";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}

// ─── 11. HighlightResultConverter ────────────────────────────────────────────
// Evaluates a LogEntry against the app's HighlightService at render time and extracts one
// piece of the result, chosen by ConverterParameter ("Background" | "Foreground" | "Bold").
// Returns UnsetValue when nothing matches, so WPF falls back to the row's normal styling.
// Because the ListView virtualizes, this only runs for visible rows — evaluation itself is
// cheap (a handful of compiled regexes/Contains checks), so this is safe to run on every render.
public class HighlightResultConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not LogEntry entry ||
            values[1] is not LumeLite.Core.Services.HighlightService service)
            return NoMatchValue(parameter);

        var result = service.Evaluate(entry);
        if (result == null)
        {
            if ((parameter as string) == "Foreground" && values.Length >= 3
                && IsDimmedBySourceFocus(entry, values[2]))
                return ThemeRes.Brush("TextSecondaryBrush", Color.FromRgb(0x8B, 0x94, 0x9E));

            return NoMatchValue(parameter);
        }

        try
        {
            return (parameter as string) switch
            {
                "Background" => new SolidColorBrush((Color)ColorConverter.ConvertFromString(result.BackgroundHex)!),
                "Foreground" => new SolidColorBrush((Color)ColorConverter.ConvertFromString(result.ForegroundHex)!),
                "Bold" => result.Bold ? FontWeights.Bold : FontWeights.Normal,
                _ => DependencyProperty.UnsetValue,
            };
        }
        catch
        {
            return NoMatchValue(parameter);
        }
    }

    // A MultiBinding's FallbackValue cannot be a DynamicResourceExtension (it isn't a
    // DependencyProperty target), so the "no rule matched" case is resolved here instead —
    // via the same live ThemeRes lookup other converters in this file already use, which also
    // means it reacts correctly if the user switches theme at runtime.
    private static object NoMatchValue(object parameter) => (parameter as string) switch
    {
        "Background" => Brushes.Transparent,
        "Foreground" => ThemeRes.Brush("TextPrimaryBrush", Color.FromRgb(0xE6, 0xED, 0xF3)),
        "Bold" => FontWeights.Normal,
        _ => DependencyProperty.UnsetValue,
    };

    private static bool IsDimmedBySourceFocus(LogEntry entry, object? focusedPath)
        => focusedPath is string focused && !string.IsNullOrEmpty(focused)
           && !string.IsNullOrEmpty(entry.SourceFile)
           && !string.Equals(entry.SourceFile, focused, StringComparison.OrdinalIgnoreCase);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => Array.Empty<object>();
}

// ─── SourceFocusDimmedConverter ──────────────────────────────────────────────

/// <summary>
/// True while a source is focused and this row belongs to a different source.
/// <para>
/// Bound on realised row containers rather than stored per entry: only the ~50 visible
/// containers are evaluated, so marking 40.000 materialised entries on every focus change
/// would cost more than the highlight is worth.
/// </para>
/// <para>
/// Rows are dimmed by switching informative text to the neutral secondary token, not by
/// lowering row opacity: opacity pushed the declared level colours below the 4.5:1 contrast
/// floor (light Info/blue was only 4.53:1 at full strength). Unfocused rows therefore use
/// neutral text and lose the tinted level badge; the focused row keeps the full colour.
/// </para>
/// </summary>
public class SourceFocusDimmedConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 2) return false;

        string? rowSource   = values[0] as string;
        string? focusedPath = values[1] as string;

        if (string.IsNullOrEmpty(focusedPath)) return false;
        if (string.IsNullOrEmpty(rowSource))   return false;

        return !string.Equals(rowSource, focusedPath, StringComparison.OrdinalIgnoreCase);
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

// ─── StringToVisibilityConverter ─────────────────────────────────────────────

/// <summary>Collapses an element whose text is empty — used for hints that are usually absent.</summary>
public class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

// ─── PanelPinChromeConverter ─────────────────────────────────────────────────

/// <summary>
/// Feeds the pin button's Opacity and ToolTip from <see cref="PanelState"/> through plain
/// property bindings rather than a nested Style with a DataTrigger. Style.BasedOn only accepts
/// StaticResource — a BasedOn="{DynamicResource FlatButton}" throws a XamlParseException as
/// soon as the control loads, because Style is not a DependencyObject and so cannot take a
/// dynamic resource reference on that property. StaticResource there would compile and run,
/// but would freeze the button's look to whichever theme was active when it first loaded,
/// since the app swaps theme dictionaries at runtime instead of rebuilding the window. Binding
/// Opacity and ToolTip directly sidesteps BasedOn entirely, leaving Button.Style free to stay
/// DynamicResource-bound. One converter instance covers both bindings via ConverterParameter
/// ("Opacity" | "ToolTip") instead of two near-identical classes.
/// </summary>
public class PanelPinChromeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool autoHidden = value is PanelState.AutoHidden;

        return (parameter as string) switch
        {
            "Opacity" => autoHidden ? 0.55 : 1.0,
            "ToolTip" => autoHidden ? "Panel anheften" : "Panel lösen — klappt an den Rand ein",
            _ => DependencyProperty.UnsetValue,
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => DependencyProperty.UnsetValue;
}
