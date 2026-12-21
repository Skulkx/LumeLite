using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Metrics;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Akkugesundheit — der einzige Analyzer, der neben Befunden auch <b>Kurven</b> erzeugt.
/// <para>
/// Datenquelle ist eine strukturierte Key-Value-Zeile des <c>BatteryService</c>
/// (<c>ACTION_BATTERY_CHANGED: level:74, …, voltage:3913, temperature:265, …</c>) sowie
/// Samsungs <i>Absolute State of Charge</i> (<c>asoc</c>), der die verbliebene Kapazität in
/// Prozent der Auslegung nennt.
/// </para>
/// <para>
/// <b>Zur Sortierfrage:</b> <see cref="MetricSeries.Append"/> verwirft stillschweigend jedes
/// Sample, das nicht neuer ist als das bisher letzte. Das ist hier unkritisch, weil
/// <see cref="OnRecord"/> in <b>globaler Zeitordnung</b> gerufen wird — die Messpunkte treffen
/// aufsteigend ein, verworfen werden höchstens exakte Zeitduplikate. Ein Analyzer, der
/// stattdessen slice-weise in Dateireihenfolge liefe, verlöre hier still Daten.
/// </para>
/// </summary>
public sealed class AndroidBatteryAnalyzer : AndroidAnalyzerBase, IMetricProducer
{
    public override string Name => "Android Battery";

    /// <summary>Ab hier gilt der Akku als deutlich gealtert (Spec 6.5).</summary>
    private const int WearWarningPercent = 80;

    /// <summary>Zehntelgrad; 450 sind 45 °C.</summary>
    private const int HotTenthsOfCelsius = 450;

    private static readonly AsciiPattern BatteryChanged = new(Encoding.UTF8.GetBytes("ACTION_BATTERY_CHANGED"));
    private static readonly AsciiPattern AsocMarker     = new(Encoding.UTF8.GetBytes("asoc: "));

    // Die Schluesselmuster tragen das fuehrende Trennzeichen mit, sonst traefe "voltage:" auch
    // in "charger_voltage:" — und zwar still, mit einem falschen Wert in der Kurve.
    private static readonly AsciiPattern KeyLevel      = new(Encoding.UTF8.GetBytes(" level:"));
    private static readonly AsciiPattern KeyStatus     = new(Encoding.UTF8.GetBytes(" status:"));
    private static readonly AsciiPattern KeyHealth     = new(Encoding.UTF8.GetBytes(" health:"));
    private static readonly AsciiPattern KeyVoltage    = new(Encoding.UTF8.GetBytes(" voltage:"));
    private static readonly AsciiPattern KeyTemp       = new(Encoding.UTF8.GetBytes(" temperature:"));
    private static readonly AsciiPattern KeyCurrentNow = new(Encoding.UTF8.GetBytes(" current_now:"));
    private static readonly AsciiPattern KeyCurrentAvg = new(Encoding.UTF8.GetBytes(" current_avg:"));

    private readonly List<(long Ticks, int Level, int TempTenths, int Voltage, int Current)> _samples = new();

    private int _worstTempTenths = int.MinValue;
    private int _lowestVoltage   = int.MaxValue;
    private int _lowestAsoc      = int.MaxValue;

    private readonly SortedDictionary<int, int> _healthStates = new();   // health-Wert -> Anzahl

    private string? _filePath;
    private string? _fileName;

    private readonly List<MetricSource> _curves = new();
    public IEnumerable<MetricSource> Curves => _curves;

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
    {
        if (!IsAndroid(ctx, orderIndex)) return;

        if (AsocMarker.ContainsIn(raw) && TryReadInt(raw, AsocMarker, out int asoc))
        {
            if (asoc < _lowestAsoc) _lowestAsoc = asoc;
            RememberSource(ctx, orderIndex);
            return;
        }

        if (!BatteryChanged.ContainsIn(raw) || !rec.HasTimestamp) return;

        RememberSource(ctx, orderIndex);

        TryReadInt(raw, KeyLevel,   out int level);
        TryReadInt(raw, KeyTemp,    out int tempTenths);
        TryReadInt(raw, KeyVoltage, out int voltage);

        // current_now ist der Momentanwert; wo er fehlt, ist current_avg die naechstbeste Quelle.
        if (!TryReadInt(raw, KeyCurrentNow, out int current))
            TryReadInt(raw, KeyCurrentAvg, out current);

        if (TryReadInt(raw, KeyHealth, out int health))
            _healthStates[health] = _healthStates.TryGetValue(health, out int n) ? n + 1 : 1;

        TryReadInt(raw, KeyStatus, out _);   // gelesen, aber derzeit nicht ausgewertet

        if (tempTenths > _worstTempTenths) _worstTempTenths = tempTenths;
        if (voltage > 0 && voltage < _lowestVoltage) _lowestVoltage = voltage;

        _samples.Add((rec.TimestampUtcTicks, level, tempTenths, voltage, current));
    }

    private void RememberSource(LogScanContext ctx, int orderIndex)
    {
        if (_filePath is not null) return;
        var slice = ctx.SliceAt(orderIndex);
        _filePath = slice.FilePath;
        _fileName = Path.GetFileName(slice.FilePath);
    }

    /// <summary>
    /// Liest die ganze Zahl hinter <paramref name="key"/>. Byteweise, ohne Zwischenstring.
    /// Gibt <c>false</c> zurück, wenn der Schlüssel fehlt oder dort keine Zahl steht — dann
    /// bleibt die Serie an dieser Stelle einfach ohne Punkt.
    /// </summary>
    private static bool TryReadInt(ReadOnlySpan<byte> raw, in AsciiPattern key, out int value)
    {
        value = 0;
        int at = key.IndexIn(raw);
        if (at < 0) return false;

        int i = at + key.Lower.Length;
        bool negative = i < raw.Length && raw[i] == (byte)'-';
        if (negative) i++;

        int digits = 0;
        while (i < raw.Length && raw[i] >= (byte)'0' && raw[i] <= (byte)'9')
        {
            value = value * 10 + (raw[i] - (byte)'0');
            i++; digits++;
            if (digits > 9) return false;
        }
        if (digits == 0) return false;
        if (negative) value = -value;
        return true;
    }

    /// <summary>
    /// Kein Iterator: <see cref="Curves"/> muss unmittelbar nach diesem Aufruf gültig sein, und
    /// ein <c>yield return</c> liefe erst beim Enumerieren (siehe <see cref="IMetricProducer"/>).
    /// </summary>
    public override IEnumerable<AnalysisResult> Finish()
    {
        BuildCurves();

        var results = new List<AnalysisResult>();

        if (_lowestAsoc != int.MaxValue)
            results.Add(new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = "Battery Wear",
                Description  = $"Remaining capacity {_lowestAsoc} % of design capacity — " +
                               $"about {100 - _lowestAsoc} % loss.",
                SuggestedFix = _lowestAsoc < WearWarningPercent
                    ? "At this value, a noticeably shorter runtime is normal; " +
                      "a replacement is worth considering."
                    : "Normal for a used device.",
                Severity     = _lowestAsoc < WearWarningPercent ? LogLevel.Warning : LogLevel.Info,
            });

        foreach (var (health, count) in _healthStates)
        {
            if (health == HealthGood) continue;
            results.Add(new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = "Battery Health Reported",
                Description  = $"The system reports health state \"{HealthName(health)}\" ({count}x).",
                SuggestedFix = "Check a health state other than GOOD — temperature, " +
                               "charger, and cable are the most common causes.",
                Severity     = health == HealthDead ? LogLevel.Critical : LogLevel.Warning,
            });
        }

        if (_worstTempTenths >= HotTenthsOfCelsius)
            results.Add(new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = "Battery Is Hot",
                Description  = $"Peak temperature {_worstTempTenths / 10.0:N1} °C.",
                SuggestedFix = "Avoid sustained load and charging at high ambient temperatures; " +
                               "heat is the biggest driver of battery aging.",
                Severity     = LogLevel.Warning,
            });

        return results;
    }

    private const int HealthGood = 2;
    private const int HealthDead = 4;

    private static string HealthName(int health) => health switch
    {
        1 => "UNKNOWN",
        2 => "GOOD",
        3 => "OVERHEAT",
        4 => "DEAD",
        5 => "OVER_VOLTAGE",
        6 => "UNSPECIFIED_FAILURE",
        7 => "COLD",
        _ => $"Code {health}",
    };

    /// <summary>
    /// Baut die vier Serien. Die Kapazität ist die Zahl gefundener Messpunkte — die Serie wächst
    /// nicht (<c>MetricSeries.cs:23-32</c>), und ohne Messpunkte entsteht gar keine.
    /// </summary>
    private void BuildCurves()
    {
        if (_samples.Count == 0 || _filePath is null) return;

        int n = _samples.Count;
        var level   = new MetricSeries("Battery Level", string.Empty, MetricUnit.Percent,     n);
        var temp    = new MetricSeries("Temperature",   string.Empty, MetricUnit.Celsius,     n);
        var voltage = new MetricSeries("Voltage",       string.Empty, MetricUnit.Millivolt,   n);
        var current = new MetricSeries("Current",       string.Empty, MetricUnit.Milliampere, n);

        foreach (var s in _samples)
        {
            level.Append(s.Ticks, s.Level);
            temp.Append(s.Ticks, s.TempTenths / 10f);
            voltage.Append(s.Ticks, s.Voltage);
            current.Append(s.Ticks, s.Current);
        }

        // Auf den Pfad der Logdatei geschluesselt: MetricStore.Remove(filePath) raeumt die
        // Kurven damit ab, sobald die Logquelle geschlossen wird.
        var source = new MetricSource(_filePath, $"{_fileName} — Battery", "#FF81C784");
        source.Add(level);
        source.Add(temp);
        source.Add(voltage);
        source.Add(current);

        _curves.Add(source);
    }
}
