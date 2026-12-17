using CommunityToolkit.Mvvm.ComponentModel;
using LumeLite.Core.Metrics;

namespace LumeLite.WPF.ViewModels;

/// <summary>One chip in the legend: a curve, whether it is drawn, and its value right now.</summary>
public partial class MetricSeriesViewModel : ObservableObject
{
    public MetricSeriesViewModel(MetricSeries series, string sourceName, string sourceFilePath, string colorHex)
    {
        Series         = series;
        SourceName     = sourceName;
        SourceFilePath = sourceFilePath;
        SeriesColorHex = colorHex;
        ColorHex       = colorHex;
    }

    public MetricSeries Series         { get; }
    public string       SourceName     { get; }

    /// <summary>
    /// Unique per source, unlike <see cref="SourceName"/> — that is only the file name, and
    /// two performance logs called the same thing from different folders are a real case, not
    /// a hypothetical one. Selection and colour keying no longer go through this (they key on
    /// the <see cref="MetricSeries"/> instance itself, which is unique on its own); kept as a
    /// building block for telling two identically-named sources apart in the UI.
    /// </summary>
    public string SourceFilePath { get; }

    /// <summary>
    /// Stable palette colour of the series, assigned once when it appears. Selecting or
    /// deselecting the chip never changes it.
    /// </summary>
    public string SeriesColorHex { get; }

    /// <summary>Shown on the chip; normally <see cref="SeriesColorHex"/>, muted while refused.</summary>
    [ObservableProperty] private string _colorHex = string.Empty;

    [ObservableProperty] private bool _isSelected;

    public string DisplayName => Series.DisplayName;

    /// <summary>Kurzform für den Chip: Komponente vorn, Zähler gekürzt dahinter.</summary>
    public string ChipLabel => MetricChipLabel.For(Series.Name, Series.Instance);

    /// <summary>
    /// Der Tooltip trägt, was die Kürzung weglässt: vollen Zählernamen und Quelle. Ohne ihn
    /// wäre die Kürzung ein Informationsverlust statt einer Verschiebung.
    /// </summary>
    public string TooltipText => $"{Series.DisplayName}\n{SourceName}";

    /// <summary>Last value, or the value under the cursor once the crosshair sets it.</summary>
    [ObservableProperty] private string _currentValueText = string.Empty;

    public void RefreshCurrentValue()
        => CurrentValueText = Series.Count == 0
            ? "—"
            : MetricUnitFormatter.Format(Series.ValueAt(Series.Count - 1), Series.Unit);
}
