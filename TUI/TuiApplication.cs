using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LumeLite.TUI;

/// <summary>Startet den Terminal.Gui-Treiber und hält das Hauptfenster am Leben.</summary>
public sealed class TuiApplication
{
    private readonly TuiWorkspace _workspace;

    public TuiApplication(TuiWorkspace workspace) => _workspace = workspace;

    public int Run(string[] args)
    {
        using IApplication app = Application.Create();
        app.Init();
        using var window = new TuiWindow(app, _workspace);

        if (args.Length > 0)
        {
            app.AddTimeout(TimeSpan.FromMilliseconds(30), () =>
            {
                _ = window.LoadInitialAsync(args);
                return false;
            });
        }

        app.Run(window);
        return 0;
    }
}

/// <summary>Hauptfenster: hält die Ansicht und öffnet den Dateidialog.</summary>
public sealed class TuiWindow : Window
{
    private readonly IApplication _app;
    private readonly TuiWorkspace _workspace;
    private readonly WorkspaceView _view;
    private bool _closed;

    public TuiWindow(IApplication app, TuiWorkspace workspace)
    {
        _app = app;
        _workspace = workspace;
        BorderStyle = LineStyle.None;

        _view = new WorkspaceView(workspace)
        {
            X = Pos.Absolute(0),
            Y = Pos.Absolute(0),
            Width = Dim.Fill(),
            Height = Dim.Fill(),
        };
        _view.OpenFilesRequested += OpenFiles;
        _view.QuitRequested += RequestStop;
        _view.ToggleMouseRequested += ToggleMouse;
        Add(_view);

        Initialized += (_, _) => _view.SetFocus();
        _workspace.StateChanged += OnWorkspaceStateChanged;
    }

    public Task LoadInitialAsync(string[] paths) => LoadFilesSafeAsync(paths);

    private async Task LoadFilesSafeAsync(IEnumerable<string> paths)
    {
        try
        {
            await _workspace.LoadFilesAsync(paths).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private void OnWorkspaceStateChanged()
    {
        if (_closed) return;
        try
        {
            _app.Invoke(() =>
            {
                if (!_closed) _view.SetNeedsDraw();
            });
        }
        catch (ObjectDisposedException)
        {
            // The terminal session ended while background work was finishing.
        }
    }

    private void ToggleMouse()
    {
        bool release = !_app.Mouse.IsMouseDisabled;
        _app.Mouse.IsMouseDisabled = release;
        _view.MouseReleased = release;
        _view.SetNeedsDraw();
    }

    private void OpenFiles()
    {
        try
        {
            using var dialog = new OpenDialog
            {
                Title = "Logdateien öffnen",
                AllowsMultipleSelection = true,
                OpenMode = OpenMode.File,
                MustExist = true,
            };
            _app.Run(dialog);
            if (dialog.Canceled) return;

            IReadOnlyList<string> paths = dialog.FilePaths;
            if (paths.Count > 0) _ = LoadFilesSafeAsync(paths);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closed = true;
            _workspace.StateChanged -= OnWorkspaceStateChanged;
            _view.OpenFilesRequested -= OpenFiles;
            _view.QuitRequested -= RequestStop;
            _view.ToggleMouseRequested -= ToggleMouse;
        }
        base.Dispose(disposing);
    }
}
