using LumeLite.Core.Models;
using Terminal.Gui.Drawing;
using Attribute = Terminal.Gui.Drawing.Attribute;
using Color = Terminal.Gui.Drawing.Color;

namespace LumeLite.TUI;

/// <summary>Farben und Attribute der TUI. 24-Bit-Farben werden vom Terminal-Treiber auf 16 Farben reduziert.</summary>
public static class TuiTheme
{
    public static readonly Color Bg = Rgb(0x0E, 0x13, 0x1B);
    public static readonly Color PanelBg = Rgb(0x14, 0x1B, 0x26);
    public static readonly Color HeaderBg = Rgb(0x1B, 0x26, 0x36);
    public static readonly Color Border = Rgb(0x3B, 0x4A, 0x60);
    public static readonly Color BorderFocus = Rgb(0x5F, 0xA8, 0xFF);
    public static readonly Color Text = Rgb(0xDC, 0xE5, 0xF2);
    public static readonly Color Muted = Rgb(0x7D, 0x8C, 0xA3);
    public static readonly Color Dim = Rgb(0x54, 0x61, 0x76);
    public static readonly Color Accent = Rgb(0x5F, 0xA8, 0xFF);
    public static readonly Color AccentBg = Rgb(0x1E, 0x3A, 0x5F);
    public static readonly Color SelectBg = Rgb(0x24, 0x46, 0x6F);
    public static readonly Color SelectDimBg = Rgb(0x1A, 0x27, 0x38);
    public static readonly Color SearchBg = Rgb(0x7A, 0x5B, 0x16);
    public static readonly Color SearchFg = Rgb(0xFF, 0xE0, 0x8A);
    public static readonly Color Critical = Rgb(0xFF, 0x5C, 0xC8);
    public static readonly Color Error = Rgb(0xFF, 0x6B, 0x6B);
    public static readonly Color Warning = Rgb(0xF5, 0xC4, 0x51);
    public static readonly Color Info = Rgb(0x66, 0xC7, 0xFF);
    public static readonly Color Debug = Rgb(0x7B, 0xD8, 0x8F);

    // Gedimmte Level-Farben für den Rest der Auswahl bei aktivem Quellenfokus:
    // 55 % der Level-Farbe auf PanelBg, analog zu TimelineChart.FocusDimOpacity.
    public static readonly Color InfoDim = Rgb(0x41, 0x7A, 0x9D);
    public static readonly Color WarningDim = Rgb(0x90, 0x78, 0x3E);
    public static readonly Color ErrorDim = Rgb(0x95, 0x47, 0x4C);
    public static readonly Color Trace = Rgb(0x8B, 0x96, 0xA8);
    public static readonly Color Unknown = Rgb(0xB0, 0xA0, 0xC0);
    public static readonly Color Live = Rgb(0x7B, 0xD8, 0x8F);

    public static readonly Attribute Base = new(Text, PanelBg);
    public static readonly Attribute Bar = new(Text, HeaderBg);
    public static readonly Attribute MutedText = new(Muted, PanelBg);
    public static readonly Attribute DimText = new(Dim, PanelBg);
    public static readonly Attribute BarMuted = new(Muted, HeaderBg);
    public static readonly Attribute BarAccent = new(Accent, HeaderBg, TextStyle.Bold);
    public static readonly Attribute BarText = new(Text, HeaderBg);
    public static readonly Attribute AccentText = new(Accent, PanelBg, TextStyle.Bold);
    public static readonly Attribute Selected = new(Text, SelectBg);
    public static readonly Attribute SelectedMuted = new(Muted, SelectBg);
    public static readonly Attribute SelectedAccent = new(Accent, SelectBg, TextStyle.Bold);
    public static readonly Attribute SelectedDim = new(Text, SelectDimBg);
    public static readonly Attribute SearchMatch = new(SearchFg, SearchBg, TextStyle.Bold);
    public static readonly Attribute MenuSelected = new(Text, SelectBg, TextStyle.Bold);
    public static readonly Attribute Footer = new(Text, HeaderBg);
    public static readonly Attribute FooterKey = new(Accent, HeaderBg, TextStyle.Bold);
    public static readonly Attribute FooterMuted = new(Muted, HeaderBg);
    public static readonly Attribute OverlayBg = new(Text, PanelBg);
    public static readonly Attribute OverlayBorder = new(Accent, PanelBg);
    public static readonly Attribute OverlayMuted = new(Muted, PanelBg);

    public static Color Rgb(byte r, byte g, byte b) => new(r, g, b, 255);

    public static Attribute Attr(Color fg, Color bg, TextStyle style = TextStyle.None) => new(fg, bg, style);

    public static Color LevelColor(LogLevel level) => level switch
    {
        LogLevel.Critical => Critical,
        LogLevel.Error => Error,
        LogLevel.Warning => Warning,
        LogLevel.Info => Info,
        LogLevel.Debug => Debug,
        LogLevel.Trace => Trace,
        _ => Unknown,
    };

    public static Color ParseHex(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string value = hex.Trim().TrimStart('#');
        if (value.Length == 8) value = value[2..];
        if (value.Length != 6) return fallback;
        if (!byte.TryParse(value.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out byte r)
            || !byte.TryParse(value.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte g)
            || !byte.TryParse(value.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
            return fallback;
        return Rgb(r, g, b);
    }
}

/// <summary>Nerd-Font-Symbole. Sie begleiten Text und tragen nie allein eine Bedeutung.</summary>
public static class TuiGlyphs
{
    public const string File = "\uF0F6";          // nf-fa-file_text_o
    public const string Folder = "\uF07B";        // nf-fa-folder
    public const string Eye = "\uF06E";           // nf-fa-eye
    public const string EyeSlash = "\uF070";      // nf-fa-eye_slash
    public const string Circle = "\uF111";        // nf-fa-circle
    public const string Play = "\uF04B";          // nf-fa-play
    public const string Pause = "\uF04C";         // nf-fa-pause
    public const string Warning = "\uF071";       // nf-fa-exclamation_triangle
    public const string Error = "\uF057";         // nf-fa-times_circle
    public const string Info = "\uF05A";          // nf-fa-info_circle
    public const string Clock = "\uF017";         // nf-fa-clock_o
    public const string Search = "\uF002";        // nf-fa-search
    public const string Filter = "\uF0B0";        // nf-fa-filter
    public const string Chart = "\uF080";         // nf-fa-bar_chart
    public const string Close = "\uF00D";         // nf-fa-times
    public const string Bug = "\uF188";           // nf-fa-bug
}
