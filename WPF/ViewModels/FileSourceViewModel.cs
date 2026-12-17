using CommunityToolkit.Mvvm.ComponentModel;
using LumeLite.Core.Models;

namespace LumeLite.WPF.ViewModels;

public partial class FileSourceViewModel : ObservableObject
{
    public LogSource Source { get; }

    public string FilePath    => Source.FilePath;
    public string DisplayName => Source.DisplayName;
    public string ColorHex    => Source.ColorHex;
    public string ParserName  => Source.ParserName;

    [ObservableProperty] private bool _isVisible = true;

    /// <summary>Set by the view model that owns the focus; the card binds to it.</summary>
    [ObservableProperty] private bool _isFocused;

    [ObservableProperty] private bool _isLiveMode;
    [ObservableProperty] private int  _entryCount;
    [ObservableProperty] private int  _errorCount;
    [ObservableProperty] private int  _warningCount;

    /// <summary>File size on disk, pre-formatted for display. Grows with the live tail.</summary>
    [ObservableProperty] private string _fileSizeText = string.Empty;

    public FileSourceViewModel(LogSource source)
    {
        Source = source;
        _isLiveMode = source.IsLiveMode;
        _entryCount = source.EntryCount;
        _fileSizeText = FormatSize(source.LastFileSize);
    }

    public void RefreshFileSize() => FileSizeText = FormatSize(Source.LastFileSize);

    /// <summary>
    /// Binary units (1 KB = 1024 B), two decimals, matching what Explorer reports.
    /// Bytes get no decimals — "812,00 B" is just noise.
    /// </summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return string.Empty;
        if (bytes < 1024) return $"{bytes} B";

        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes / 1024.0;
        int unit = 0;

        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }

        return $"{value:N2} {units[unit]}";
    }
}
