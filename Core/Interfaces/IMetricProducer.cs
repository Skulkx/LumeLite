using LumeLite.Core.Metrics;

namespace LumeLite.Core.Interfaces;

/// <summary>
/// Ein <see cref="IRecordAnalyzer"/>, der neben Befunden auch Kurven erzeugt.
/// <para>
/// <b>Reihenfolge beachten:</b> <see cref="Curves"/> ist erst gültig, nachdem
/// <see cref="IRecordAnalyzer.Finish"/> vollständig durchlaufen wurde. Bei den meisten
/// Analyzern ist <c>Finish</c> ein Iterator und läuft überhaupt erst beim Enumerieren — wer
/// die Kurven vorher liest, bekommt eine leere Liste.
/// </para>
/// </summary>
public interface IMetricProducer
{
    IEnumerable<MetricSource> Curves { get; }
}
