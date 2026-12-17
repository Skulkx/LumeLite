using System.Text.Json;
using System.Text.Json.Serialization;
using LumeLite.Core.Models;

namespace LumeLite.Core.Services;

public class SessionService
{
    /// <summary>
    /// Session files are local configuration, not a data store: anything above this size is
    /// treated as corrupt rather than read into memory. Same value applies to WPF and TUI.
    /// </summary>
    public const int MaxSessionFileBytes = 4 * 1024 * 1024;

    private static readonly string DefaultSessionFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LumeLite", "session.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // SessionUiState uses NaN for an unset window position; without this option the whole
        // save throws and the catch below silently discards the session.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        MaxDepth = 64
    };

    private readonly string _sessionFile;

    public SessionService() : this(null) { }

    /// <summary>Allows tests to round-trip a session without touching the user's real session file.</summary>
    public SessionService(string? sessionFilePath)
        => _sessionFile = sessionFilePath ?? DefaultSessionFile;

    public AppSession Load()
    {
        try
        {
            using var stream = new FileStream(
                _sessionFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length == 0 || stream.Length > MaxSessionFileBytes) return new AppSession();

            byte[] bytes = new byte[stream.Length];
            int total = 0;
            while (total < bytes.Length)
            {
                int read = stream.Read(bytes, total, bytes.Length - total);
                if (read == 0) break;
                total += read;
            }
            if (total == 0) return new AppSession();

            ReadOnlySpan<byte> json = bytes.AsSpan(0, total);
            if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF)
                json = json[3..];
            return JsonSerializer.Deserialize<AppSession>(json, JsonOpts) ?? new AppSession();
        }
        catch { return new AppSession(); }
    }

    public void Save(AppSession session)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_sessionFile);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            session.SavedAt = DateTime.Now;
            File.WriteAllText(_sessionFile, JsonSerializer.Serialize(session, JsonOpts));
        }
        catch { /* non-critical */ }
    }

    public string SessionFilePath => _sessionFile;
}
