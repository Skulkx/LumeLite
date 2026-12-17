using LumeLite.Core.Metrics;
using LumeLite.Core.Models;

namespace LumeLite.Core.Services;

/// <summary>
/// Was ein Analyselauf hergibt: Befunde, Statistik und die Kurven, die ein
/// <see cref="Interfaces.IMetricProducer"/> nebenbei gebaut hat.
/// <para>
/// Ein Record und kein Tupel: bei zwei Rückgaben war <c>(a, b)</c> vertretbar, bei drei wird
/// aus jeder Aufrufstelle ein Ratespiel über die Reihenfolge.
/// </para>
/// </summary>
public sealed record AnalysisRun(
    List<AnalysisResult> Results,
    LogStatistics        Statistics,
    List<MetricSource>   Curves);
