using System.Drawing;
using LumeLite.TUI;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;

namespace LumeLite.TuiTests;

/// <summary>
/// Fährt die echte Terminal.Gui-Anwendung mit dem ANSI-Treiber und führt Schritte auf dem
/// Oberflächen-Thread aus. So lassen sich Tastatur, Maus und gezeichnete Bildschirmbilder
/// testen, ohne ein Terminal zu öffnen.
/// </summary>
public sealed class UiTestSession : IDisposable
{
    private readonly TuiWorkspace _workspace;
    private readonly List<Func<bool>> _steps = [];
    private IApplication? _app;
    private TuiWindow? _window;
    private WorkspaceView? _view;
    private bool _timedOut;

    public UiTestSession(TuiWorkspace workspace) => _workspace = workspace;

    public Dictionary<string, string> Screens { get; } = new();
    public Dictionary<string, string> Notes { get; } = new();

    public void Step(string name, Action<WorkspaceView> action)
    {
        _steps.Add(() =>
        {
            action(View);
            Redraw();
            Screens[name] = DumpScreen();
            return true;
        });
    }

    public void Capture(string name)
    {
        _steps.Add(() =>
        {
            Redraw();
            Screens[name] = DumpScreen();
            return true;
        });
    }

    public void Note(string name, Func<WorkspaceView, string> read)
    {
        _steps.Add(() =>
        {
            Notes[name] = read(View);
            return true;
        });
    }

    public void Wait(string name, Func<bool> condition)
    {
        int ticks = 0;
        _steps.Add(() =>
        {
            if (condition() || ticks++ > 600)
            {
                if (ticks > 600) _timedOut = true;
                Redraw();
                Screens[name] = DumpScreen();
                return true;
            }
            return false;
        });
    }

    public void WaitIdle(string name)
        => Wait(name, () => !_workspace.IsFiltering && !_workspace.IsSearching
                           && !_workspace.IsStatsComputing && !_workspace.IsAnalyzing);

    public void Run(int width, int height)
    {
        IApplication app = Application.Create();
        _app = app;
        app.ForceDriver = "ansi";
        app.Init();
        app.Driver!.SetScreenSize(width, height);
        _window = new TuiWindow(app, _workspace);
        _view = _window.SubViews.OfType<WorkspaceView>().Single();

        _steps.Insert(0, Warmup());
        int index = 0;
        bool sized = false;

        app.AddTimeout(TimeSpan.FromMilliseconds(10), () =>
        {
            if (!sized)
            {
                // The ANSI driver picks up the real console size when the session starts, so the
                // requested test size is applied after the loop is running.
                app.Driver!.SetScreenSize(width, height);
                sized = true;
            }
            while (index < _steps.Count)
            {
                if (!_steps[index]()) return true;
                index++;
            }
            app.RequestStop();
            return false;
        });

        app.Run(_window);
        Assert.False(_timedOut, "Das UI-Skript hat das Warten auf einen Zustand überschritten.");
    }

    private Func<bool> Warmup()
    {
        int ticks = 0;
        return () => ++ticks >= 3;
    }

    private WorkspaceView View => _view ?? throw new InvalidOperationException("Session not running");

    private void Redraw() => (_app ?? throw new InvalidOperationException()).LayoutAndDraw(forceRedraw: true);

    private string DumpScreen()
    {
        IDriver driver = (_app ?? throw new InvalidOperationException()).Driver!;
        var lines = new List<string>();
        for (int row = 0; row < driver.Rows; row++)
        {
            var builder = new System.Text.StringBuilder();
            for (int col = 0; col < driver.Cols; col++)
            {
                string text = driver.Contents![row, col].Grapheme;
                builder.Append(string.IsNullOrEmpty(text) ? " " : text);
            }
            lines.Add(builder.ToString().TrimEnd());
        }
        return string.Join("\n", lines);
    }

    /// <summary>Foreground color of one rendered cell, for attribute assertions such as dimming.</summary>
    public Terminal.Gui.Drawing.Color? ForegroundAt(int column, int row)
    {
        IDriver driver = (_app ?? throw new InvalidOperationException()).Driver!;
        return driver.Contents![row, column].Attribute?.Foreground;
    }

    /// <summary>Background color of one rendered cell, for assertions such as selection tinting.</summary>
    public Terminal.Gui.Drawing.Color? BackgroundAt(int column, int row)
    {
        IDriver driver = (_app ?? throw new InvalidOperationException()).Driver!;
        return driver.Contents![row, column].Attribute?.Background;
    }

    public static void Type(WorkspaceView view, string text)
    {
        foreach (char ch in text)
            view.NewKeyDownEvent(new Key(ch));
    }

    public static void Click(WorkspaceView view, int column, int row, bool shift = false)
    {
        var mouse = new Mouse
        {
            Position = new Point(column, row),
            ScreenPosition = new Point(column, row),
            Flags = shift ? MouseFlags.LeftButtonClicked | MouseFlags.Shift : MouseFlags.LeftButtonClicked,
        };
        view.NewMouseEvent(mouse);
    }

    public static void DoubleClick(WorkspaceView view, int column, int row)
    {
        var mouse = new Mouse
        {
            Position = new Point(column, row),
            ScreenPosition = new Point(column, row),
            Flags = MouseFlags.LeftButtonDoubleClicked,
        };
        view.NewMouseEvent(mouse);
    }

    public void Dispose()
    {
        _window?.Dispose();
        _app?.Dispose();
        _window = null;
        _app = null;
    }
}
