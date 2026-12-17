using System;
using LumeLite.Core.Models;

namespace LumeLite.WPF.ViewModels;

public class LogEntryViewModel
{
    public LogEntry Entry { get; }

    public LogEntryViewModel(LogEntry entry)
    {
        Entry = entry;
    }

    // UI-only state (not in Core model)
    public bool IsSelected { get; set; }

    // Delegate all LogEntry properties for convenience
    public long      Id             => Entry.Id;
    public DateTime? Timestamp      => Entry.Timestamp;
    public LogLevel  Level          => Entry.Level;
    public string    Message        => Entry.Message;
    public string?   Category       => Entry.Category;
    public string    SourceFile     => Entry.SourceFile;
    public string    SourceFileName => Entry.SourceFileName;
    public string    RawLine        => Entry.RawLine;
}
