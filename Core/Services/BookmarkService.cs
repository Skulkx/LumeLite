using LumeLite.Core.Models;

namespace LumeLite.Core.Services;

public class BookmarkService
{
    private readonly List<Bookmark> _bookmarks = new();

    public IReadOnlyList<Bookmark> Bookmarks => _bookmarks.AsReadOnly();

    public event Action? BookmarksChanged;

    public Bookmark Add(LogEntry entry, string note = "")
    {
        var bookmark = new Bookmark
        {
            EntryId = entry.Id,
            Note = note,
            SourceFile = entry.SourceFile,
            EntryTimestamp = entry.Timestamp,
            EntryMessage = entry.Message.Length > 200 ? entry.Message[..200] + "…" : entry.Message,
        };
        _bookmarks.Add(bookmark);
        BookmarksChanged?.Invoke();
        return bookmark;
    }

    public void Remove(Guid id)
    {
        var idx = _bookmarks.FindIndex(b => b.Id == id);
        if (idx >= 0) { _bookmarks.RemoveAt(idx); BookmarksChanged?.Invoke(); }
    }

    public bool IsBookmarked(long entryId) => _bookmarks.Any(b => b.EntryId == entryId);

    public void LoadFrom(IEnumerable<Bookmark> bookmarks)
    {
        _bookmarks.Clear();
        _bookmarks.AddRange(bookmarks);
        BookmarksChanged?.Invoke();
    }

    public void Clear() { _bookmarks.Clear(); BookmarksChanged?.Invoke(); }
}
