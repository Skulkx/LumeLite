using System;
using System.Windows;
using System.Windows.Controls;

namespace LumeLite.WPF.Controls;

/// <summary>
/// Frame around <see cref="TimelineChart"/>: the resolution picker, the Fit button and the
/// readout of the visible range. Holds no drawing logic of its own.
/// </summary>
public partial class TimelineControl : UserControl
{
    /// <summary>Label plus bucket width in ticks; 0 means "let the grid choose".</summary>
    private static readonly (string Label, long Ticks)[] Resolutions =
    [
        ("Auto",   0),
        ("1 s",    TimeSpan.TicksPerSecond),
        ("10 s",   TimeSpan.TicksPerSecond * 10),
        ("1 min",  TimeSpan.TicksPerMinute),
        ("5 min",  TimeSpan.TicksPerMinute * 5),
        ("1 h",    TimeSpan.TicksPerHour),
    ];

    private ITimelineHost? _host;

    /// <summary>Set while the combo box is being synced from the host, so echoing back is a no-op.</summary>
    private bool _isSyncing;

    public TimelineControl()
    {
        InitializeComponent();

        ResolutionBox.ItemsSource       = Resolutions.Select(r => r.Label).ToList();
        ResolutionBox.SelectedIndex     = 0;

        DataContextChanged += (_, e) => AttachHost(e.NewValue as ITimelineHost);
        Loaded             += (_, _) => UpdateRangeLabel();
    }

    private void AttachHost(ITimelineHost? host)
    {
        if (ReferenceEquals(_host, host)) return;

        if (_host != null) _host.TimelineChanged -= OnTimelineChanged;
        _host = host;
        if (_host != null) _host.TimelineChanged += OnTimelineChanged;

        UpdateRangeLabel();
    }

    private void OnTimelineChanged() => Dispatcher.BeginInvoke(UpdateRangeLabel);

    private void Resolution_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing || _host == null) return;

        int index = ResolutionBox.SelectedIndex;
        if ((uint)index < (uint)Resolutions.Length)
            _host.BucketWidthTicks = Resolutions[index].Ticks;
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => _host?.FitView();

    private void ZoomIn_Click(object sender, RoutedEventArgs e)  => ZoomBy(0.8);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomBy(1.25);

    /// <summary>Zooms about the centre of the visible window. SetViewWindow clamps to the
    /// data span and the minimum one-second width.</summary>
    private void ZoomBy(double factor)
    {
        if (_host is null) return;

        long start = _host.ViewStartUtcTicks;
        long end   = _host.ViewEndUtcTicks;
        if (end <= start) return;

        long center = start + (end - start) / 2;
        long span   = Math.Max(TimeSpan.TicksPerSecond, (long)((end - start) * factor));
        _host.SetViewWindow(center - span / 2, center + span / 2);
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e) => _host?.ClearTimeRanges();

    private void UpdateRangeLabel()
    {
        if (_host == null || _host.DataEndUtcTicks <= _host.DataStartUtcTicks)
        {
            RangeLabel.Text = string.Empty;
            return;
        }

        var from = new DateTime(_host.ViewStartUtcTicks, DateTimeKind.Utc).ToLocalTime();
        var to   = new DateTime(_host.ViewEndUtcTicks,   DateTimeKind.Utc).ToLocalTime();

        // Same day is by far the common case; repeating the date there is just noise.
        RangeLabel.Text = from.Date == to.Date
            ? $"{from:dd.MM.yyyy HH:mm:ss} – {to:HH:mm:ss}"
            : $"{from:dd.MM.yyyy HH:mm} – {to:dd.MM.yyyy HH:mm}";

        // The host may drop a pinned width that no longer fits the window, so the combo
        // box follows the host rather than assuming its own selection still holds.
        _isSyncing = true;
        try
        {
            int index = Array.FindIndex(Resolutions, r => r.Ticks == _host.BucketWidthTicks);
            ResolutionBox.SelectedIndex = index >= 0 ? index : 0;
        }
        finally { _isSyncing = false; }
    }
}
