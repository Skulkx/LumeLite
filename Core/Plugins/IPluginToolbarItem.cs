using System.ComponentModel;
using System.Windows.Input;

namespace LumeLite.Core.Plugins;

/// <summary>
/// A declarative toolbar entry. The shell renders it as a toggle button, so the plugin keeps
/// ownership of what the button does and how it looks, while WPF knows nothing about the
/// feature behind it.
/// </summary>
public interface IPluginToolbarItem : INotifyPropertyChanged
{
    /// <summary>Label while unchecked, e.g. "Record".</summary>
    string Label { get; }

    /// <summary>Label while checked, e.g. "Stop".</summary>
    string ActiveLabel { get; }

    /// <summary>Small leading glyph, e.g. a recording dot.</summary>
    string Glyph { get; }

    /// <summary>Colour of <see cref="Glyph"/> as <c>#RRGGBB</c>.</summary>
    string AccentBrushHex { get; }

    string ToolTip { get; }

    /// <summary>Executed when the button is clicked.</summary>
    ICommand Command { get; }

    /// <summary>Checked state; raise <see cref="INotifyPropertyChanged.PropertyChanged"/> when it changes.</summary>
    bool IsChecked { get; }
}
