using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using LumeLite.Core.Metrics;
using LumeLite.Core.Plugins;

namespace LumeLite.Plugins.PerfCounterRecorder;

/// <summary>
/// Records the machine's performance counters once a second into a live <see cref="MetricSource"/>.
/// Formerly part of the WPF shell's view model; now a plugin so the log viewer ships without a
/// recorder unless the plugin folder is present.
/// </summary>
public sealed class PerfCounterRecorderPlugin : ILogViewerPlugin
{
    private readonly ICounterSource? _injectedSource;

    private IPluginHost?        _host;
    private ICounterSource?     _source;
    private MetricStore?        _store;
    private MetricSampler?      _sampler;
    private DispatcherTimer?    _timer;
    private RecorderToolbarItem? _item;

    /// <summary>Used by the plugin loader.</summary>
    public PerfCounterRecorderPlugin()
    {
    }

    /// <summary>Lets tests hand in a fake counter source without touching real counters.</summary>
    public PerfCounterRecorderPlugin(ICounterSource source) => _injectedSource = source;

    public string Id          => "perfcounter-recorder";
    public string DisplayName => "Performance counter recorder";

    /// <summary>
    /// The sampler is created eagerly only when a source was injected (tests); the real
    /// Windows counter source is built on the first Toggle. Opening every counter - enumerating
    /// the hundreds of GPU Engine instances included - took well over a second and used to
    /// block application startup before the main window was even shown.
    /// </summary>
    public MetricSampler? Sampler => _sampler;

    public bool IsRecording => _sampler?.IsRecording ?? false;

    public void Initialize(IPluginHost host)
    {
        _host  = host;
        _store = host.Services.GetService(typeof(MetricStore)) as MetricStore
                 ?? throw new InvalidOperationException("MetricStore is not registered.");

        if (_injectedSource is not null) EnsureSampler();

        _item = new RecorderToolbarItem(Toggle);
        host.AddToolbarItem(_item);
    }

    private void EnsureSampler()
    {
        if (_sampler is not null || _host is null || _store is null) return;

        try
        {
            _source = _injectedSource ?? new WindowsCounterSource(PerfCounterNames.FromRegistry());
            _sampler = new MetricSampler(_source, _store);
            _sampler.Sampled += () => _host?.NotifyMetricDataChanged();
        }
        catch (Exception ex)
        {
            _host.SetStatus($"Performance counters unavailable: {ex.Message}");
        }
    }

    private void Toggle()
    {
        if (_item is null || _host is null || _store is null) return;

        EnsureSampler();
        if (_sampler is null || _source is null) return;

        if (_sampler.IsRecording)
        {
            _sampler.Stop();
            _timer?.Stop();
            _item.SetChecked(false);
            _host.SetStatus("Recording stopped");
            return;
        }

        // Not a single counter opened. The usual cause is membership: reading performance data
        // needs the "Performance Log Users" group, and a fresh membership only takes effect
        // after signing out and back in. Starting anyway would record an empty source and hide
        // the reason from the user.
        if (_source.Unavailable.Count == _source.CounterCount)
        {
            _host.SetStatus("No performance counters could be opened. Add your account to the "
                          + "\"Performance Log Users\" group and sign out and back in.");
            return;
        }

        _sampler.Start($"Live \u2014 {DateTime.Now:HH:mm:ss}",
                       MetricPalette.ColorAt(_store.Sources.Count));

        // A missing counter never sinks the recording, but the source has to say so - a curve
        // that is simply absent is otherwise indistinguishable from one that is flat.
        if (_source.Unavailable.Count > 0)
            _sampler.Current!.Note =
                $"{_source.Unavailable.Count} of {_source.CounterCount} counters unavailable";

        _timer ??= CreateSampleTimer();
        _timer.Start();
        _item.SetChecked(true);
        _host.SetStatus("Recording performance counters.");
    }

    private DispatcherTimer CreateSampleTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => _sampler?.Tick(DateTime.UtcNow.Ticks);
        return timer;
    }

    public void Shutdown()
    {
        _timer?.Stop();
        _sampler?.Dispose();
    }

    private sealed class RecorderToolbarItem : IPluginToolbarItem
    {
        private bool _isChecked;

        public RecorderToolbarItem(Action toggle)
        {
            Command = new RelayCommand(toggle);
        }

        public string Label          => "Record";
        public string ActiveLabel    => "Stop";
        public string Glyph          => "\u25CF";
        public string AccentBrushHex => "#E8453A";
        public string ToolTip        => "Record CPU, memory, disk and GPU counters once a second";
        public ICommand Command      { get; }

        public bool IsChecked
        {
            get => _isChecked;
            private set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public void SetChecked(bool value) => IsChecked = value;

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;

        public RelayCommand(Action execute) => _execute = execute;

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => _execute();

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }
    }
}
