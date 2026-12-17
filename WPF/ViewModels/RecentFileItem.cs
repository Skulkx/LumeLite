using System.IO;

namespace LumeLite.WPF.ViewModels;

/// <summary>One entry in the empty-state recent files row.</summary>
public sealed record RecentFileItem(string FilePath)
{
    public string DisplayName => Path.GetFileName(FilePath);
}
