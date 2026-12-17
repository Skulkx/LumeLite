namespace LumeLite.Core.Models;

/// <summary>Minimal comma-separated line splitter that honours double-quoted fields.</summary>
public static class CsvLine
{
    public static string[] Split(string line)
    {
        var result = new List<string>();
        bool inQuote = false;
        var current = new System.Text.StringBuilder();
        foreach (char ch in line)
        {
            if (ch == '"') { inQuote = !inQuote; continue; }
            if (ch == ',' && !inQuote) { result.Add(current.ToString()); current.Clear(); continue; }
            current.Append(ch);
        }
        result.Add(current.ToString());
        return result.ToArray();
    }
}
