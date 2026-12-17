using Xunit;

namespace LumeLite.TuiTests;

public sealed class ControlCharacterRenderTests : IDisposable
{
    private readonly WorkspaceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task ControlCharactersInLogLinesNeverReachTheScreen()
    {
        string path = _fixture.WriteLog("control.log",
            "2026-12-15 10:00:00,000 ERROR [Web] - bad\u001b[31mred\u0007bell\u007f");
        await _fixture.Workspace.LoadFilesAsync([path]);
        await _fixture.Workspace.WaitForIdleAsync();

        using var ui = new UiTestSession(_fixture.Workspace);
        ui.Capture("loaded");
        ui.Run(120, 30);

        string screen = ui.Screens["loaded"];
        foreach (char bad in new[] { '\u001b', '\u0007', '\u007f' })
        {
            int at = screen.IndexOf(bad);
            if (at >= 0)
            {
                string around = screen.Substring(Math.Max(0, at - 30), Math.Min(80, screen.Length - Math.Max(0, at - 30)))
                    .Replace("\u001b", "<ESC>").Replace("\u0007", "<BEL>").Replace("\u007f", "<DEL>");
                Assert.Fail($"control char U+{(int)bad:X4} at {at}: {around}");
            }
        }
        Assert.Contains("bad", screen);
        Assert.Contains("red", screen);
    }
}
