using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using Xunit;

namespace LumeLite.Tests.Services;

public class SessionHardeningTests : IDisposable
{
    private readonly List<string> _temp = new();

    private string NewPath()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mlv2-session-{Guid.NewGuid():N}.json");
        _temp.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (string path in _temp) { try { File.Delete(path); } catch { /* best effort */ } }
    }

    [Fact]
    public void MissingOrEmptySessionReturnsEmptySession()
    {
        string path = NewPath();

        Assert.Empty(new SessionService(path).Load().RecentFiles);

        File.WriteAllBytes(path, Array.Empty<byte>());
        Assert.Empty(new SessionService(path).Load().RecentFiles);
    }

    [Fact]
    public void OversizedSessionIsIgnoredWithoutReadingIt()
    {
        string path = NewPath();
        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            fs.SetLength(SessionService.MaxSessionFileBytes + 1L);

        AppSession session = new SessionService(path).Load();

        Assert.Empty(session.Sources);
        Assert.Empty(session.RecentFiles);
        Assert.Empty(session.HighlightRules);
    }

    [Fact]
    public void DeeplyNestedSessionIsIgnoredInsteadOfOverflowing()
    {
        string path = NewPath();
        File.WriteAllText(path, new string('[', 200) + new string(']', 200), Encoding.UTF8);

        AppSession session = new SessionService(path).Load();

        Assert.Empty(session.Sources);
        Assert.Empty(session.RecentFiles);
    }

    [Fact]
    public void CorruptSessionIsIgnored()
    {
        string path = NewPath();
        File.WriteAllText(path, "{ not json", Encoding.UTF8);

        Assert.Empty(new SessionService(path).Load().RecentFiles);
    }

    [Fact]
    public void ValidSessionWithBomRoundTrips()
    {
        string path = NewPath();
        const string json = """{"RecentFiles":["C:\\logs\\app.log"]}""";
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.Equal(@"C:\logs\app.log", Assert.Single(new SessionService(path).Load().RecentFiles));
    }
}
