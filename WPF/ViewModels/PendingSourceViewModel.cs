using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LumeLite.WPF.ViewModels;

/// <summary>
/// Placeholder card for a log file that is being indexed. It appears before the real
/// FileSourceViewModel exists, so the sources panel shows progress instead of staying empty.
/// </summary>
public partial class PendingSourceViewModel : ObservableObject
{
    public string FilePath { get; }
    public string DisplayName { get; }

    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _isIndeterminate;

    public PendingSourceViewModel(string filePath)
    {
        FilePath = filePath;
        DisplayName = Path.GetFileName(filePath);
    }
}
